using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai.Data;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Ai.Jobs;

/// <summary>
/// Drops agent session state that has been idle past the retention window, in every tenant.
///
/// Only the four session columns are cleared — the conversation and its transcript stay. A serialized
/// session carries a pending tool approval, and one that has sat for a week is both stale and a
/// standing spend risk; the transcript is the durable record and is never touched here.
/// </summary>
public sealed class ClearStaleAgentSessionsJob(
    IServiceScopeFactory scopeFactory,
    ILogger<ClearStaleAgentSessionsJob> logger)
{
    private const int RetentionDays = 7;

    [AutomaticRetry(Attempts = 3, DelaysInSeconds = [30, 120, 600])]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // A recurring job is registered without a tenant, so none is ambient. Each tenant is handled
        // in its own scope, which also points AiDbContext at that tenant's dedicated database.
        List<AppTenantInfo> tenants;
        using (var scope = scopeFactory.CreateScope())
        {
            var tenantStore = scope.ServiceProvider.GetRequiredService<IMultiTenantStore<AppTenantInfo>>();
            tenants = (await tenantStore.GetAllAsync().ConfigureAwait(false)).ToList();
        }

        DateTime cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
        int total = 0;
        foreach (var tenant in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += await ClearTenantAsync(tenant, cutoff, cancellationToken).ConfigureAwait(false);
        }

        if (total > 0 && logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Cleared {Total} stale agent sessions across {TenantCount} tenants",
                total, tenants.Count);
        }
    }

    private async Task<int> ClearTenantAsync(AppTenantInfo tenant, DateTime cutoff, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>()
                .MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);
            var db = scope.ServiceProvider.GetRequiredService<AiDbContext>();

            var stale = await db.AiConversations
                .Where(c => c.SessionState != null && (c.UpdatedAtUtc ?? c.CreatedAtUtc) < cutoff)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (stale.Count == 0)
            {
                return 0;
            }

            foreach (var conversation in stale)
            {
                conversation.ClearSession();
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return stale.Count;
        }
#pragma warning disable CA1031 // One tenant's database being unreachable must not stop the others.
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to clear stale agent sessions for tenant {TenantId}", tenant.Id);
            return 0;
        }
#pragma warning restore CA1031
    }
}