using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Monitoring;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Jobs;

/// <summary>
/// Heartbeat for every live sandbox. The vendor reclaims a sandbox at its expiry and a turn that
/// outlives it loses its workspace, so renewal is not an optimisation — it is what makes a long
/// agent run survivable.
///
/// Renews a lease once it is halfway to expiry: frequent enough to never be near the cliff, sparse
/// enough not to hammer the vendor's control plane.
/// </summary>
public sealed class SandboxRenewalJob(
    IServiceScopeFactory scopeFactory,
    IOptions<AiOptions> options,
    IAiSandboxJobHeartbeatRecorder heartbeatRecorder,
    ILogger<SandboxRenewalJob> logger)
{
    [AutomaticRetry(Attempts = 3, DelaysInSeconds = [30, 120, 600])]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        const string jobName = "sandbox-renewal";
        await heartbeatRecorder.StartedAsync(jobName, cancellationToken).ConfigureAwait(false);
        try
        {
            await RunCoreAsync(cancellationToken).ConfigureAwait(false);
            await heartbeatRecorder.SucceededAsync(jobName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await heartbeatRecorder.FailedAsync(jobName, exception, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task RunCoreAsync(CancellationToken cancellationToken)
    {
        List<AppTenantInfo> tenants;
        using (var scope = scopeFactory.CreateScope())
        {
            var tenantStore = scope.ServiceProvider.GetRequiredService<IMultiTenantStore<AppTenantInfo>>();
            tenants = (await tenantStore.GetAllAsync().ConfigureAwait(false)).ToList();
        }

        int count = 0;
        foreach (AppTenantInfo tenant in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            count += await RenewTenantAsync(tenant, cancellationToken).ConfigureAwait(false);
        }

        int tenantCount = tenants.Count;
        if (count > 0 && logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Renewed {Count} sandbox lease(s) across {TenantCount} tenant(s)", count, tenantCount);
        }
    }

    private async Task<int> RenewTenantAsync(AppTenantInfo tenant, CancellationToken cancellationToken)
    {
        try
        {
            using IServiceScope scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>()
                .MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);

            AiDbContext db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
            AiSandboxLeaseStore store = scope.ServiceProvider.GetRequiredService<AiSandboxLeaseStore>();

            AiSandboxOptions settings = options.Value.Sandbox;
            TimeSpan lifetime = TimeSpan.FromSeconds(settings.SandboxTimeoutSeconds);
            DateTime halfway = DateTime.UtcNow.Add(lifetime / 2);
            DateTime idleCutoff = DateTime.UtcNow.AddSeconds(-settings.IdleGraceSeconds);

            // Only a lease that is still being used is worth renewing. An idle one is the reaper's
            // business — parked where the backend can pause, released where it cannot — so renewal
            // must not be the thing keeping an abandoned sandbox alive.
            List<Guid> due = await db.AiSandboxLeases
                .AsNoTracking()
                .Where(l => l.Status == AiLeaseStatus.Active
                    && l.ExpiresAtUtc <= halfway
                    && l.LastActivityAtUtc >= idleCutoff)
                .Select(l => l.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            int renewed = 0;
            foreach (Guid leaseId in due)
            {
                if (await store.RenewAsync(leaseId, cancellationToken).ConfigureAwait(false))
                {
                    renewed++;
                }
            }

            return renewed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One tenant's failure must not stop the others: they are independent databases.
            logger.LogError(ex, "Failed to renew sandbox leases for tenant {Tenant}", tenant.Id);
            return 0;
        }
    }
}