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
using Microsoft.Extensions.Options;

namespace FSH.Modules.Files.Jobs;

/// <summary>
/// Daily purge of soft-deleted files past the retention window. Every distinct final object and
/// leftover staging object is removed before any database row is hard-deleted. Object bytes are
/// refunded only by <c>QuotaMeteredStorageService.RemoveAsync</c>; this job adjusts only pending
/// reservations, avoiding a second refund for published content.
/// </summary>
public sealed class PurgeDeletedFilesJob(
    IServiceScopeFactory scopeFactory,
    IStorageService storage,
    IQuotaService quotas,
    IOptions<FilesOptions> options,
    ILogger<PurgeDeletedFilesJob> logger)
{
    [AutomaticRetry(Attempts = 2, DelaysInSeconds = [300, 1800])]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        List<AppTenantInfo> tenants;
        using (var scope = scopeFactory.CreateScope())
        {
            var tenantStore = scope.ServiceProvider.GetRequiredService<IMultiTenantStore<AppTenantInfo>>();
            tenants = (await tenantStore.GetAllAsync().ConfigureAwait(false)).ToList();
        }

        var cutoff = DateTimeOffset.UtcNow.AddDays(-options.Value.SoftDeleteRetentionDays);
        int total = 0;
        foreach (var tenant in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += await PurgeTenantAsync(tenant, cutoff, cancellationToken).ConfigureAwait(false);
        }

        if (total > 0 && logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Hard-purged {Total} soft-deleted file assets across {TenantCount} tenants",
                total, tenants.Count);
        }
    }

    private async Task<int> PurgeTenantAsync(AppTenantInfo tenant, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>()
                .MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);
            var db = scope.ServiceProvider.GetRequiredService<FilesDbContext>();

            var candidates = await db.FileAssets
                .AsNoTracking()
                .IgnoreQueryFilters([QueryFilters.SoftDelete])
                .Where(f => f.IsDeleted && f.DeletedOnUtc != null && f.DeletedOnUtc < cutoff)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (candidates.Count == 0)
            {
                return 0;
            }

            var ids = candidates.Select(f => f.Id).ToList();
            var revisions = await db.FileRevisions
                .AsNoTracking()
                .Where(r => ids.Contains(r.FileAssetId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var revisionsByAsset = revisions.ToLookup(r => r.FileAssetId);
            var purged = new List<Guid>();

            foreach (var asset in candidates)
            {
                try
                {
                    var assetRevisions = revisionsByAsset[asset.Id].ToList();
                    foreach (var pending in assetRevisions.Where(r => r.Status == FileRevisionStatus.PendingUpload))
                    {
                        // Track the revision so the reconciled reservation survives a failed object delete.
                        var tracked = db.FileRevisions.Local.FirstOrDefault(r => r.Id == pending.Id);
                        if (tracked is null)
                        {
                            db.FileRevisions.Attach(pending);
                            tracked = pending;
                        }
                        await FileCleanupSupport.ReconcilePendingReservationAsync(
                            tracked, db, storage, quotas, tenant.Id, cancellationToken).ConfigureAwait(false);
                    }

                    var keys = FileCleanupSupport.FinalKeys(asset, assetRevisions)
                        .Concat(FileCleanupSupport.StagingKeys(assetRevisions))
                        .Distinct(StringComparer.Ordinal);
                    foreach (var key in keys)
                    {
                        await FileCleanupSupport.RemoveAndConfirmAsync(storage, key, cancellationToken).ConfigureAwait(false);
                    }

                    purged.Add(asset.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex,
                        "Deleted file purge retained asset {FileAssetId} for tenant {TenantId} after a storage or quota failure",
                        asset.Id, tenant.Id);
                }
            }

            if (purged.Count == 0)
            {
                return 0;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (FileCleanupSupport.IsInMemory(db))
            {
                // EF InMemory has no ExecuteUpdate/ExecuteDelete. The test harness has no soft-delete
                // interceptor, so RemoveRange is a hard delete there; PostgreSQL keeps the bulk path.
                var assetsToDelete = await db.FileAssets
                    .IgnoreQueryFilters([QueryFilters.SoftDelete])
                    .Where(f => purged.Contains(f.Id))
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                var revisionsToDelete = await db.FileRevisions
                    .Where(r => purged.Contains(r.FileAssetId))
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                db.FileRevisions.RemoveRange(revisionsToDelete);
                db.FileAssets.RemoveRange(assetsToDelete);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Clear the asset -> current revision pointer before removing the referenced rows.
                await db.FileAssets
                    .IgnoreQueryFilters([QueryFilters.SoftDelete])
                    .Where(f => purged.Contains(f.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.CurrentRevisionId, (Guid?)null), cancellationToken)
                    .ConfigureAwait(false);
                await db.FileRevisions
                    .Where(r => purged.Contains(r.FileAssetId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
                await db.FileAssets
                    .IgnoreQueryFilters([QueryFilters.SoftDelete])
                    .Where(f => purged.Contains(f.Id))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Hard-purged {Count} soft-deleted file assets for tenant {TenantId}",
                    purged.Count, tenant.Id);
            }
            return purged.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Deleted file purge failed for tenant {TenantId}", tenant.Id);
            return 0;
        }
    }
}
