using System.Diagnostics;
using System.Net;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Eventing.Abstractions;
using FSH.Framework.Persistence;
using FSH.Framework.Quota;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Quota;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts.Events;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Features.v1.Internal;
using FSH.Modules.Files.Jobs;
using FSH.Modules.Files.Localization;
using FSH.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Files.Services;

public sealed partial class FileRevisionPublisher(
    FilesDbContext db,
    IStorageService storage,
    IFileScanner scanner,
    IQuotaService quotas,
    IOutboxWriter outbox,
    IMultiTenantContextAccessor<AppTenantInfo> tenantAccessor,
    ILogger<FileRevisionPublisher> logger)
{
    public async Task<FileAssetDto> PublishAsync(
        Guid fileAssetId,
        Guid revisionId,
        string tenantId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        FileAssetDto? result = null;
        string? copiedKey = null;
        var strategy = db.Database.CreateExecutionStrategy();

        try
        {
            await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                copiedKey = null;
                IDbContextTransaction? transaction = null;
                if (db.Database.IsNpgsql())
                {
                    transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                }

                try
                {
                    var asset = await LoadLockedAsync(fileAssetId, ct).ConfigureAwait(false)
                        ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
                    var revision = await db.FileRevisions
                        .FirstOrDefaultAsync(r => r.Id == revisionId && r.FileAssetId == fileAssetId, ct)
                        .ConfigureAwait(false)
                        ?? throw new NotFoundException("file revision not found").Localized<FilesResources>("Files.RevisionNotFound");

                    if (!string.Equals(revision.CreatedByUserId, userId, StringComparison.Ordinal))
                    {
                        throw new ForbiddenException("not your pending file").Localized<FilesResources>("Files.NotYourPendingFile");
                    }
                    if (revision.Status != FileRevisionStatus.PendingUpload)
                    {
                        throw new CustomException("file already finalized", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                            .Localized<FilesResources>("Files.AlreadyFinalized");
                    }
                    if (asset.IsDeleted)
                    {
                        throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
                    }
                    if (string.IsNullOrWhiteSpace(revision.StagingStorageKey))
                    {
                        throw new CustomException("upload not received", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                            .Localized<FilesResources>("Files.UploadNotReceived");
                    }

                    var head = await storage.HeadObjectAsync(revision.StagingStorageKey, ct).ConfigureAwait(false)
                        ?? throw new CustomException("upload not received", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                            .Localized<FilesResources>("Files.UploadNotReceived");
                    var maxAllowed = revision.SizeBytes + Math.Max(1024L, revision.SizeBytes / 100);
                    if (head.SizeBytes > maxAllowed)
                    {
                        revision.Fail();
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                        throw new CustomException(
                            $"uploaded size ({head.SizeBytes}) exceeds declared ({revision.SizeBytes})",
                            (IEnumerable<string>?)null,
                            HttpStatusCode.BadRequest)
                            .Localized<FilesResources>("Files.UploadedSizeExceedsDeclared", head.SizeBytes, revision.SizeBytes);
                    }
                    if (!string.Equals(head.ContentType, revision.ContentType, StringComparison.OrdinalIgnoreCase))
                    {
                        revision.Fail();
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                        throw new CustomException("uploaded content-type mismatch", (IEnumerable<string>?)null, HttpStatusCode.BadRequest)
                            .Localized<FilesResources>("Files.ContentTypeMismatch");
                    }

                    var adjustment = head.SizeBytes - revision.ReservedBytes;
                    if (adjustment > 0)
                    {
                        var quota = await quotas.CheckAndRecordAsync(
                            tenantId, QuotaResource.StorageBytes, adjustment, ct).ConfigureAwait(false);
                        if (!quota.Allowed)
                        {
                            throw new CustomException(
                                $"Storage quota exceeded ({quota.CurrentUsage}/{quota.Limit} bytes).",
                                (IEnumerable<string>?)null,
                                (HttpStatusCode)507)
                                .Localized<FilesResources>("Files.StorageQuotaExceeded", quota.CurrentUsage, quota.Limit);
                        }
                    }
                    else if (adjustment < 0)
                    {
                        await quotas.RecordAsync(tenantId, QuotaResource.StorageBytes, adjustment, ct).ConfigureAwait(false);
                    }
                    revision.ReconcileReservation(head.SizeBytes);
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);

                    var scanResult = await scanner.ScanAsync(revision.StagingStorageKey, ct).ConfigureAwait(false);
                    if (scanResult == ScanStatus.Infected && revision.Source == FileRevisionSource.Replacement)
                    {
                        revision.Fail();
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                        throw new CustomException("upload rejected by scanner", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                            .Localized<FilesResources>("Files.UploadRejected");
                    }

                    var finalKey = StorageKeyBuilder.FinalFromStaging(revision.StagingStorageKey);
                    if (!await storage.ExistsAsync(finalKey, ct).ConfigureAwait(false))
                    {
                        await storage.CopyAsync(revision.StagingStorageKey, finalKey, ct).ConfigureAwait(false);
                        copiedKey = finalKey;
                    }

                    var nextVersion = await db.FileRevisions
                        .Where(r => r.FileAssetId == fileAssetId && r.VersionNumber != null)
                        .Select(r => r.VersionNumber ?? 0)
                        .DefaultIfEmpty()
                        .MaxAsync(ct).ConfigureAwait(false) + 1;
                    var oldKey = asset.CurrentRevisionId is null ? null : asset.StorageKey;
                    revision.Publish(nextVersion, finalKey, head.SizeBytes, scanResult);
                    if (!asset.Revisions.Any(r => r.Id == revision.Id))
                    {
                        asset.AddRevision(revision);
                    }
                    asset.ApplyCurrentRevision(revision);

                    await outbox.AddAsync(new FileFinalizedIntegrationEvent(
                        Guid.CreateVersion7(),
                        DateTime.UtcNow,
                        tenantId,
                        Activity.Current?.Id ?? Guid.NewGuid().ToString(),
                        "Files",
                        asset.Id,
                        asset.OwnerType,
                        asset.OwnerId,
                        revision.ContentType,
                        revision.SizeBytes,
                        (int)asset.Status,
                        revision.Id,
                        nextVersion), ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(oldKey) && !string.Equals(oldKey, finalKey, StringComparison.Ordinal))
                    {
                        await outbox.AddAsync(NewKeyChangedEvent(asset, oldKey, finalKey), ct).ConfigureAwait(false);
                    }

                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(ct).ConfigureAwait(false);
                    }

                    result = FileAssetMapper.ToDto(asset,
                        asset.Visibility == Visibility.Public ? storage.BuildPublicUrl(asset.StorageKey) : null);
                }
                finally
                {
                    if (transaction is not null)
                    {
                        await transaction.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (copiedKey is not null)
        {
            try
            {
                await FileCleanupSupport.RemoveAndConfirmAsync(storage, copiedKey, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception cleanupError) when (cleanupError is not OperationCanceledException)
            {
                LogCopyCleanupFailed(logger, cleanupError, fileAssetId, revisionId);
            }
            throw;
        }

        if (result is null)
        {
            throw new InvalidOperationException("File revision publish completed without a result.");
        }

        db.ChangeTracker.Clear();
        var published = await db.FileRevisions.AsNoTracking()
            .FirstAsync(r => r.Id == revisionId, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(published.StagingStorageKey))
        {
            try
            {
                await FileCleanupSupport.RemoveAndConfirmAsync(storage, published.StagingStorageKey, cancellationToken).ConfigureAwait(false);
                db.ChangeTracker.Clear();
                var tracked = await db.FileRevisions.FirstAsync(r => r.Id == revisionId, cancellationToken).ConfigureAwait(false);
                tracked.ClearStagingStorageKey();
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogStagingCleanupDeferred(logger, ex, fileAssetId, revisionId);
            }
        }

        return result;
    }

    public async Task<FileAssetDto> RestoreAsync(
        Guid fileAssetId,
        Guid revisionId,
        string userId,
        string? note,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            IDbContextTransaction? transaction = null;
            if (db.Database.IsNpgsql())
            {
                transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            }

            try
            {
                var asset = await LoadLockedAsync(fileAssetId, ct).ConfigureAwait(false)
                    ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
                var source = await db.FileRevisions
                    .FirstOrDefaultAsync(r => r.Id == revisionId && r.FileAssetId == fileAssetId, ct)
                    .ConfigureAwait(false)
                    ?? throw new NotFoundException("file revision not found").Localized<FilesResources>("Files.RevisionNotFound");
                if (asset.IsDeleted || asset.Status != FileAssetStatus.Available || source.Status != FileRevisionStatus.Available)
                {
                    throw new CustomException("file is not available", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                        .Localized<FilesResources>("Files.NotAvailable");
                }
                if (asset.CurrentRevisionId == source.Id)
                {
                    return FileAssetMapper.ToDto(asset,
                        asset.Visibility == Visibility.Public ? storage.BuildPublicUrl(asset.StorageKey) : null);
                }

                var nextVersion = await db.FileRevisions
                    .Where(r => r.FileAssetId == fileAssetId && r.VersionNumber != null)
                    .Select(r => r.VersionNumber ?? 0)
                    .DefaultIfEmpty()
                    .MaxAsync(ct).ConfigureAwait(false) + 1;
                var oldKey = asset.StorageKey;
                var restored = FileRevision.CreateRestored(Guid.CreateVersion7(), source, nextVersion, userId, note);
                asset.AddRevision(restored);
                asset.ApplyCurrentRevision(restored);
                if (!string.Equals(oldKey, restored.StorageKey, StringComparison.Ordinal))
                {
                    await outbox.AddAsync(NewKeyChangedEvent(asset, oldKey, restored.StorageKey!), ct).ConfigureAwait(false);
                }

                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }

                return FileAssetMapper.ToDto(asset,
                    asset.Visibility == Visibility.Public ? storage.BuildPublicUrl(asset.StorageKey) : null);
            }
            finally
            {
                if (transaction is not null)
                {
                    await transaction.DisposeAsync().ConfigureAwait(false);
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private Task<FileAsset?> LoadLockedAsync(Guid fileAssetId, CancellationToken ct)
    {
        var query = db.Database.IsNpgsql()
            ? db.FileAssets.FromSqlRaw(
                $$"""SELECT * FROM "{{FilesDbContext.Schema}}"."FileAssets" WHERE "Id" = {0} FOR UPDATE""",
                fileAssetId)
            : db.FileAssets.Where(f => f.Id == fileAssetId);
        return query.IgnoreQueryFilters([QueryFilters.SoftDelete]).FirstOrDefaultAsync(ct);
    }

    private FileStorageKeyChangedIntegrationEvent NewKeyChangedEvent(FileAsset asset, string oldKey, string newKey) => new(
        Guid.NewGuid(),
        DateTime.UtcNow,
        tenantAccessor.MultiTenantContext?.TenantInfo?.Id,
        Activity.Current?.Id ?? Guid.NewGuid().ToString(),
        "Files",
        asset.Id,
        asset.OwnerType,
        asset.OwnerId,
        oldKey,
        newKey,
        asset.Visibility,
        asset.Visibility == Visibility.Public ? storage.BuildPublicUrl(newKey) : null);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "[Files] could not remove unpublished copy for file {FileAssetId} revision {RevisionId}")]
    private static partial void LogCopyCleanupFailed(ILogger logger, Exception exception, Guid fileAssetId, Guid revisionId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "[Files] staging cleanup deferred for file {FileAssetId} revision {RevisionId}")]
    private static partial void LogStagingCleanupDeferred(ILogger logger, Exception exception, Guid fileAssetId, Guid revisionId);
}
