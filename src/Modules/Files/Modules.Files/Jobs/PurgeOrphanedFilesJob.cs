using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Persistence;
using FSH.Framework.Quota;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Files.Jobs;

/// <summary>
/// Hourly cleanup for expired/failed pending revisions, legacy pending assets, and staging objects
/// left behind after publishing. Pending reservations are reconciled to actual staging bytes before
/// removal; the metered storage service then refunds those actual bytes, net-releasing the reservation.
/// </summary>
public sealed class PurgeOrphanedFilesJob(
    IServiceScopeFactory scopeFactory,
    IStorageService storage,
    IQuotaService quotas,
    ILogger<PurgeOrphanedFilesJob> logger)
{
    [AutomaticRetry(Attempts = 3, DelaysInSeconds = [30, 120, 600])]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        List<AppTenantInfo> tenants;
        using (var scope = scopeFactory.CreateScope())
        {
            var tenantStore = scope.ServiceProvider.GetRequiredService<IMultiTenantStore<AppTenantInfo>>();
            tenants = (await tenantStore.GetAllAsync().ConfigureAwait(false)).ToList();
        }

        var now = DateTimeOffset.UtcNow;
        int total = 0;
        foreach (var tenant in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += await PurgeTenantAsync(tenant, now, cancellationToken).ConfigureAwait(false);
        }

        if (total > 0 && logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Purged {Total} orphaned revision(s) or asset(s) across {TenantCount} tenants",
                total, tenants.Count);
        }
    }

    private async Task<int> PurgeTenantAsync(AppTenantInfo tenant, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>()
                .MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);
            var db = scope.ServiceProvider.GetRequiredService<FilesDbContext>();

            var revisionIds = await db.FileRevisions
                .AsNoTracking()
                .Where(r => r.Status == FileRevisionStatus.Failed
                    || (r.Status == FileRevisionStatus.PendingUpload
                        && r.UploadDeadline != null
                        && r.UploadDeadline < now)
                    || ((r.Status == FileRevisionStatus.Available || r.Status == FileRevisionStatus.Quarantined)
                        && r.StagingStorageKey != null))
                .OrderBy(r => r.Id)
                .Select(r => r.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var legacyAssetIds = await db.FileAssets
                .AsNoTracking()
                .IgnoreQueryFilters([QueryFilters.SoftDelete])
                .Where(f => f.Status == FileAssetStatus.PendingUpload
                    && f.UploadDeadline != null
                    && f.UploadDeadline < now
                    && !db.FileRevisions.Any(r => r.FileAssetId == f.Id))
                .OrderBy(f => f.Id)
                .Select(f => f.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            int purged = 0;
            foreach (var revisionId in revisionIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await PurgeRevisionAsync(db, revisionId, tenant.Id, now, cancellationToken).ConfigureAwait(false))
                    {
                        purged++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex,
                        "Orphaned revision purge retained revision {FileRevisionId} for tenant {TenantId}",
                        revisionId, tenant.Id);
                }
            }

            foreach (var assetId in legacyAssetIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await PurgeLegacyPendingAssetAsync(db, assetId, now, cancellationToken).ConfigureAwait(false))
                    {
                        purged++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex,
                        "Orphaned asset purge retained asset {FileAssetId} for tenant {TenantId}",
                        assetId, tenant.Id);
                }
            }

            return purged;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Orphaned file purge failed for tenant {TenantId}", tenant.Id);
            return 0;
        }
    }

    private async Task<bool> PurgeRevisionAsync(
        FilesDbContext db,
        Guid revisionId,
        string tenantId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var fileAssetId = await db.FileRevisions
            .AsNoTracking()
            .Where(r => r.Id == revisionId)
            .Select(r => r.FileAssetId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (fileAssetId == Guid.Empty)
        {
            return false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var asset = await LoadLockedAssetAsync(db, fileAssetId, cancellationToken).ConfigureAwait(false);
        var revision = await db.FileRevisions
            .FirstOrDefaultAsync(r => r.Id == revisionId, cancellationToken)
            .ConfigureAwait(false);
        if (asset is null || revision is null)
        {
            return false;
        }

        var deleteRevision = revision.Status == FileRevisionStatus.Failed
            || (revision.Status == FileRevisionStatus.PendingUpload
                && revision.UploadDeadline != null
                && revision.UploadDeadline < now);
        var clearStaging = !deleteRevision
            && revision.Status is FileRevisionStatus.Available or FileRevisionStatus.Quarantined
            && revision.StagingStorageKey != null;
        if (!deleteRevision && !clearStaging)
        {
            return false;
        }

        if (deleteRevision)
        {
            await FileCleanupSupport.ReconcilePendingReservationAsync(
                revision, db, storage, quotas, tenantId, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(revision.StagingStorageKey))
            {
                try
                {
                    await FileCleanupSupport.RemoveAndConfirmAsync(
                        storage, revision.StagingStorageKey, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Keep the already-reconciled reservation so a retry does not adjust it twice.
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    throw;
                }
            }

            db.FileRevisions.Remove(revision);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (asset.Status == FileAssetStatus.PendingUpload
                && !await db.FileRevisions.AnyAsync(r => r.FileAssetId == asset.Id, cancellationToken).ConfigureAwait(false))
            {
                if (FileCleanupSupport.IsInMemory(db))
                {
                    db.FileAssets.Remove(asset);
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await db.FileAssets
                        .Where(f => f.Id == asset.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.CurrentRevisionId, (Guid?)null), cancellationToken)
                        .ConfigureAwait(false);
                    await db.FileAssets
                        .Where(f => f.Id == asset.Id)
                        .ExecuteDeleteAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        else
        {
            await FileCleanupSupport.RemoveAndConfirmAsync(
                storage, revision.StagingStorageKey!, cancellationToken).ConfigureAwait(false);
            revision.ClearStagingStorageKey();
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> PurgeLegacyPendingAssetAsync(
        FilesDbContext db,
        Guid assetId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var asset = await LoadLockedAssetAsync(db, assetId, cancellationToken).ConfigureAwait(false);
        if (asset is null
            || asset.Status != FileAssetStatus.PendingUpload
            || asset.UploadDeadline == null
            || asset.UploadDeadline >= now
            || await db.FileRevisions.AnyAsync(r => r.FileAssetId == asset.Id, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await FileCleanupSupport.RemoveAndConfirmAsync(storage, asset.StorageKey, cancellationToken).ConfigureAwait(false);
        if (FileCleanupSupport.IsInMemory(db))
        {
            db.FileAssets.Remove(asset);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await db.FileAssets
                .Where(f => f.Id == asset.Id)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static Task<FileAsset?> LoadLockedAssetAsync(FilesDbContext db, Guid assetId, CancellationToken ct)
    {
        var query = db.Database.IsNpgsql()
            ? db.FileAssets.FromSqlRaw(
                $$"""SELECT * FROM "{{FilesDbContext.Schema}}"."FileAssets" WHERE "Id" = {0} FOR UPDATE""",
                assetId)
            : db.FileAssets.Where(f => f.Id == assetId);

        return query
            .IgnoreQueryFilters([QueryFilters.SoftDelete])
            .FirstOrDefaultAsync(ct);
    }
}
