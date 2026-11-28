using FSH.Framework.Quota;
using FSH.Framework.Shared.Quota;
using FSH.Framework.Storage;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Files.Jobs;

internal static class FileCleanupSupport
{
    public static bool IsInMemory(FilesDbContext db) =>
        string.Equals(db.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal);

    public static IReadOnlyList<string> FinalKeys(FileAsset asset, IEnumerable<FileRevision> revisions)
    {
        var keys = revisions
            .Select(r => r.StorageKey)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (keys.Count == 0 && !string.IsNullOrWhiteSpace(asset.StorageKey))
        {
            // Rows from before revision support have only the snapshot key.
            keys.Add(asset.StorageKey);
        }

        return keys;
    }

    public static IReadOnlyList<string> StagingKeys(IEnumerable<FileRevision> revisions) => revisions
        .Select(r => r.StagingStorageKey)
        .Where(key => !string.IsNullOrWhiteSpace(key))
        .Select(key => key!)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    public static async Task RemoveAndConfirmAsync(
        IStorageService storage,
        string storageKey,
        CancellationToken cancellationToken)
    {
        await storage.RemoveAsync(storageKey, cancellationToken).ConfigureAwait(false);
        if (await storage.ExistsAsync(storageKey, cancellationToken).ConfigureAwait(false))
        {
            // Do not put the full key in logs or exception text.
            throw new InvalidOperationException("Object is still present after delete.");
        }
    }

    public static async Task ReconcilePendingReservationAsync(
        FileRevision revision,
        FilesDbContext db,
        IStorageService storage,
        IQuotaService quotas,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var actualBytes = string.IsNullOrWhiteSpace(revision.StagingStorageKey)
            ? 0
            : await storage.GetSizeAsync(revision.StagingStorageKey, cancellationToken).ConfigureAwait(false);
        var adjustment = actualBytes - revision.ReservedBytes;
        if (adjustment != 0)
        {
            await quotas.RecordAsync(
                tenantId,
                QuotaResource.StorageBytes,
                adjustment,
                cancellationToken).ConfigureAwait(false);
        }

        revision.ReconcileReservation(actualBytes);
        // Persist the reconciled reservation before object deletion. If deletion fails, the next run
        // releases only the remaining reservation and cannot apply the same adjustment twice.
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public static bool IsLegacyPublicKey(string? storageKey) =>
        !string.IsNullOrWhiteSpace(storageKey)
        && !storageKey.StartsWith(StorageVisibilityRoot.Public, StringComparison.Ordinal)
        && !storageKey.StartsWith(StorageVisibilityRoot.Private, StringComparison.Ordinal);
}
