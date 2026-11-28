using System.Diagnostics;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Eventing.Abstractions;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts.Events;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Files.Services;

/// <summary>
/// Changes a <see cref="FileAsset"/> and moves every distinct immutable object referenced by its
/// revisions when the visibility root no longer matches. Legacy assets without revisions continue to
/// use their current snapshot key.
/// <para>
/// <b>Serialization.</b> Everything happens while holding the file's row lock (<c>SELECT … FOR UPDATE</c>
/// on PostgreSQL) inside one transaction, and the row and revisions are re-read after the lock is taken.
/// A visibility migration, restore or replacement racing this operation therefore runs one after the other.
/// </para>
/// <para>
/// <b>Move order.</b> Copy each distinct key → commit all revision references, the current snapshot and
/// one <see cref="FileStorageKeyChangedIntegrationEvent"/> per moved key → delete old objects only when
/// unreferenced. The outbox retries deferred deletes. Copies made by a failed attempt are discarded and
/// their metered bytes refunded by the storage decorator.
/// </para>
/// </summary>
public sealed partial class FileStorageRelocator(
    FilesDbContext db,
    IStorageService storage,
    IOutboxWriter outbox,
    IMultiTenantContextAccessor<AppTenantInfo> tenantAccessor,
    ILogger<FileStorageRelocator> logger)
{
    /// <summary>
    /// Locks the file's row, re-reads it and its revisions, applies <paramref name="mutate"/> and saves,
    /// relocating every distinct final object when the visibility root no longer matches.
    /// <paramref name="mutate"/> returns <c>false</c> to leave the row untouched.
    /// </summary>
    public async Task<FileAsset?> ApplyAsync(
        Guid fileAssetId,
        Func<FileAsset, bool> mutate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        FileAsset? result = null;
        List<string> supersededKeys = [];
        List<string> copiedKeys = [];
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async ct =>
            {
                // A retried attempt starts from the database again, not from the failed attempt's state.
                db.ChangeTracker.Clear();
                result = null;
                supersededKeys = [];
                copiedKeys = [];

                await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                var asset = await LoadLockedAsync(fileAssetId, ct).ConfigureAwait(false);
                if (asset is null)
                {
                    return;
                }

                var revisions = await db.FileRevisions
                    .Where(r => r.FileAssetId == fileAssetId)
                    .ToListAsync(ct)
                    .ConfigureAwait(false);
                if (!mutate(asset))
                {
                    result = asset;
                    return;
                }

                var oldKeys = revisions
                    .Select(r => r.StorageKey)
                    .Where(key => !string.IsNullOrWhiteSpace(key))
                    .Select(key => key!)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (oldKeys.Count == 0 && !string.IsNullOrWhiteSpace(asset.StorageKey))
                {
                    // Compatibility with rows created before FileRevisions existed.
                    oldKeys.Add(asset.StorageKey);
                }

                foreach (var oldKey in oldKeys)
                {
                    var newKey = StorageKeyBuilder.ForVisibility(oldKey, asset.Visibility);
                    if (string.Equals(oldKey, newKey, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // Skip the copy only on a confirmed hit: ExistsAsync reports false on store errors,
                    // while CopyAsync throws on a missing source or store failure.
                    if (!await storage.ExistsAsync(newKey, ct).ConfigureAwait(false))
                    {
                        await storage.CopyAsync(oldKey, newKey, ct).ConfigureAwait(false);
                        copiedKeys.Add(newKey);
                    }

                    foreach (var revision in revisions.Where(r =>
                        string.Equals(r.StorageKey, oldKey, StringComparison.Ordinal)))
                    {
                        revision.RelocateStorage(newKey);
                    }
                    if (string.Equals(asset.StorageKey, oldKey, StringComparison.Ordinal))
                    {
                        asset.RelocateStorage(newKey);
                    }

                    supersededKeys.Add(oldKey);
                }

                if (supersededKeys.Count == 0)
                {
                    await db.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct).ConfigureAwait(false);
                    result = asset;
                    return;
                }

                // Keep tracked changes if the commit fails so an execution-strategy retry can save them.
                await db.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct).ConfigureAwait(false);
                foreach (var oldKey in supersededKeys)
                {
                    var newKey = StorageKeyBuilder.ForVisibility(oldKey, asset.Visibility);
                    await outbox.AddAsync(NewEvent(asset, oldKey, newKey), ct).ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                db.ChangeTracker.AcceptAllChanges();
                result = asset;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (copiedKeys.Count > 0)
        {
            // No committed row references these copies. RemoveAsync also refunds their metered bytes.
            await DiscardCopiesAsync(fileAssetId, copiedKeys, ex).ConfigureAwait(false);
            throw;
        }

        if (result is not null)
        {
            foreach (var oldKey in supersededKeys.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    // The row already points elsewhere. The outbox retries this until the old object is
                    // gone, including when a historical revision still protects it from deletion.
                    await DeleteIfUnreferencedAsync(result.Id, oldKey, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogDeleteDeferred(logger, ex, result.Id);
                }
            }

            if (supersededKeys.Count > 0)
            {
                LogRelocated(logger, result.Id, supersededKeys.Count);
            }
        }

        return result;
    }

    /// <summary>
    /// Deletes the object at <paramref name="storageKey"/> once no current asset snapshot or file
    /// revision references it, holding <paramref name="fileAssetId"/>'s row lock so a concurrent move
    /// cannot copy into the key while it is being deleted. Throws when the object is still present so
    /// the outbox retries. A referenced key is left alone and counts as done.
    /// </summary>
    public async Task DeleteIfUnreferencedAsync(Guid fileAssetId, string storageKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageKey);

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            _ = await LoadLockedAsync(fileAssetId, ct).ConfigureAwait(false);

            var referenced = await db.FileRevisions
                .AnyAsync(r => r.StorageKey == storageKey, ct)
                .ConfigureAwait(false);
            if (!referenced)
            {
                referenced = await db.FileAssets
                    .IgnoreQueryFilters([QueryFilters.SoftDelete])
                    .AnyAsync(f => f.StorageKey == storageKey, ct)
                    .ConfigureAwait(false);
            }

            if (!referenced)
            {
                await storage.RemoveAsync(storageKey, ct).ConfigureAwait(false);

                // Providers swallow delete errors, so confirm the object is actually gone.
                if (await storage.ExistsAsync(storageKey, ct).ConfigureAwait(false))
                {
                    throw new InvalidOperationException(
                        $"Superseded object of file {fileAssetId} is still present after delete.");
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    // Best-effort and not tied to the caller's token. Each copy is checked independently so a shared
    // destination or a concurrent committed reference is never removed.
    private async Task DiscardCopiesAsync(Guid fileAssetId, IEnumerable<string> copiedKeys, Exception failure)
    {
        LogCommitFailed(logger, failure, fileAssetId);
        foreach (var copiedKey in copiedKeys.Distinct(StringComparer.Ordinal))
        {
            try
            {
                await DeleteIfUnreferencedAsync(fileAssetId, copiedKey, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogDiscardCopyFailed(logger, ex, fileAssetId);
            }
        }
    }

    // Row lock + fresh read. EF identity resolution would otherwise hand back an already-tracked instance
    // with stale values, hence the ChangeTracker.Clear() at the start of each attempt.
    private Task<FileAsset?> LoadLockedAsync(Guid fileAssetId, CancellationToken ct)
    {
        var query = db.Database.IsNpgsql()
            ? db.FileAssets.FromSqlRaw(
                $$"""SELECT * FROM "{{FilesDbContext.Schema}}"."FileAssets" WHERE "Id" = {0} FOR UPDATE""",
                fileAssetId)
            : db.FileAssets.Where(f => f.Id == fileAssetId); // no portable row lock; single-writer only

        return query
            .IgnoreQueryFilters([QueryFilters.SoftDelete])
            .FirstOrDefaultAsync(ct);
    }

    private FileStorageKeyChangedIntegrationEvent NewEvent(FileAsset asset, string oldKey, string newKey) => new(
        Id: Guid.NewGuid(),
        OccurredOnUtc: DateTime.UtcNow,
        TenantId: tenantAccessor.MultiTenantContext?.TenantInfo?.Id,
        CorrelationId: Activity.Current?.Id ?? Guid.NewGuid().ToString(),
        Source: "Files",
        FileAssetId: asset.Id,
        OwnerType: asset.OwnerType,
        OwnerId: asset.OwnerId,
        OldStorageKey: oldKey,
        NewStorageKey: newKey,
        Visibility: asset.Visibility,
        NewPublicUrl: asset.Visibility == Visibility.Public ? storage.BuildPublicUrl(newKey) : null);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "[Files] relocated {ObjectCount} distinct object(s) for file {FileAssetId}")]
    private static partial void LogRelocated(ILogger logger, Guid fileAssetId, int objectCount);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "[Files] move of file {FileAssetId} failed after copying object(s); removing unreferenced copies")]
    private static partial void LogCommitFailed(ILogger logger, Exception exception, Guid fileAssetId);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "[Files] could not remove an unused copy for file {FileAssetId}; it stays orphaned and charged to quota")]
    private static partial void LogDiscardCopyFailed(ILogger logger, Exception exception, Guid fileAssetId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "[Files] could not delete a superseded object of file {FileAssetId} yet; the outbox retries it")]
    private static partial void LogDeleteDeferred(ILogger logger, Exception exception, Guid fileAssetId);
}
