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

namespace FSH.Modules.Ai.Jobs;

/// <summary>
/// The idle policy, applied to every lease in every tenant. Compute nobody is using is cost, so a
/// conversation that stops talking lets its sandbox move on: parked where the backend can pause,
/// released where it cannot.
///
/// The vendor deletes an expired sandbox itself, so the work here is mostly bookkeeping — but the
/// sandbox id is kept on the row until this runs, because a "still alive" case is exactly the one
/// that leaks money.
/// </summary>
public sealed class SandboxReaperJob(
    IServiceScopeFactory scopeFactory,
    IAiSandboxJobHeartbeatRecorder heartbeatRecorder,
    ILogger<SandboxReaperJob> logger)
{
    [AutomaticRetry(Attempts = 3, DelaysInSeconds = [30, 120, 600])]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        const string jobName = "sandbox-reaper";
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

        int released = 0;
        int suspended = 0;
        foreach (AppTenantInfo tenant in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (int tenantReleased, int tenantSuspended) = await SweepTenantAsync(tenant, cancellationToken)
                .ConfigureAwait(false);
            released += tenantReleased;
            suspended += tenantSuspended;
        }

        int tenantCount = tenants.Count;
        if (released + suspended > 0 && logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Sandbox sweep across {TenantCount} tenant(s): {Released} released, {Suspended} suspended",
                tenantCount, released, suspended);
        }
    }

    private async Task<(int Released, int Suspended)> SweepTenantAsync(
        AppTenantInfo tenant, CancellationToken cancellationToken)
    {
        try
        {
            using IServiceScope scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>()
                .MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);

            AiDbContext db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
            AiSandboxLeaseStore store = scope.ServiceProvider.GetRequiredService<AiSandboxLeaseStore>();
            Microsoft.Extensions.Options.IOptions<AiOptions> settings =
                scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>();
            AiSandboxOptions sandbox = settings.Value.Sandbox;
            DateTime now = DateTime.UtcNow;
            DateTime suspendedBefore = now.AddSeconds(-sandbox.SuspendRetentionSeconds);
            DateTime pendingBefore = now.AddSeconds(-Math.Max(600, sandbox.SandboxTimeoutSeconds * 2));

            // Three ways a lease has to move, and only the first is the vendor's own clock:
            //   1. Active past its expiry — our renewal job is down, or it was never renewed. Gone.
            //   2. Active and its idle deadline has passed — nobody is using it. Parked where the
            //      backend can pause, so the workspace survives; released where it cannot, because
            //      without pause an idle sandbox is pure cost.
            //   3. Suspended past the retention window — no compute, but it still holds a paused
            //      slot and the workspace's value decays. Paused-slot pressure can cut this short;
            //      that eviction lives in AiSandboxLeaseStore.SuspendAsync.
            List<AiSandboxLease> due = await db.AiSandboxLeases
                .Where(l => (l.Status == AiLeaseStatus.Active && l.ExpiresAtUtc < now)
                    || (l.Status == AiLeaseStatus.Active && l.SuspendDueAtUtc <= now)
                    || (l.Status == AiLeaseStatus.Suspended && l.SuspendedAtUtc < suspendedBefore)
                    || (l.Status == AiLeaseStatus.Pending && l.CreatedAtUtc < pendingBefore)
                    || l.Status == AiLeaseStatus.Releasing)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            bool canPause = sandbox.SupportsPause;
            int released = 0;
            int suspended = 0;
            foreach (AiSandboxLease lease in due)
            {
                bool finished = lease.Status is AiLeaseStatus.Suspended
                    or AiLeaseStatus.Releasing
                    or AiLeaseStatus.Pending
                    || lease.IsPastExpiry(now)
                    || !canPause;

                if (lease.Status is AiLeaseStatus.Pending)
                {
                    lease.Release(now);
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    released++;
                }
                else if (finished)
                {
                    await store.ReleaseAsync(lease.Id, cancellationToken).ConfigureAwait(false);
                    released++;
                }
                else
                {
                    await store.SuspendAsync(lease.Id, cancellationToken).ConfigureAwait(false);
                    suspended++;
                }
            }

            return (released, suspended);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to sweep sandbox leases for tenant {Tenant}", tenant.Id);
            return (0, 0);
        }
    }
}