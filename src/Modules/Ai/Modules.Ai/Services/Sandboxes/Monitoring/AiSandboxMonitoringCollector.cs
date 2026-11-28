using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Sandboxes.Monitoring;

public sealed class AiSandboxMonitoringCollector(
    IServiceScopeFactory scopeFactory,
    IOptions<AiOptions> options,
    IAiSandboxDeploymentIdentity deployment,
    IAiSandboxMonitoringStore store,
    IAiSandboxJobHeartbeatRecorder heartbeatRecorder,
    TimeProvider timeProvider,
    ILogger<AiSandboxMonitoringCollector> logger)
{
    private const string MonitoringJobName = "sandbox-monitoring";
    private static readonly string[] JobNames = ["sandbox-renewal", "sandbox-reaper", MonitoringJobName];
    private static readonly TimeSpan MetricsWindow = TimeSpan.FromHours(24);

    public async ValueTask<AiSandboxMonitoringSnapshot> CaptureAsync(CancellationToken cancellationToken = default)
    {
        await heartbeatRecorder.StartedAsync(MonitoringJobName, cancellationToken).ConfigureAwait(false);

        try
        {
            AiSandboxMonitoringSnapshot snapshot = await BuildSnapshotAsync(cancellationToken).ConfigureAwait(false);
            await store.SetAsync(deployment.Id, snapshot, cancellationToken).ConfigureAwait(false);
            await heartbeatRecorder.SucceededAsync(MonitoringJobName, cancellationToken).ConfigureAwait(false);
            return snapshot;
        }
        catch (Exception exception)
        {
            await heartbeatRecorder.FailedAsync(MonitoringJobName, exception, CancellationToken.None).ConfigureAwait(false);
            logger.LogError(exception, "Failed to capture sandbox monitoring snapshot for {Deployment}", deployment.Id);
            throw new InvalidOperationException("Sandbox monitoring snapshot capture failed.", exception);
        }
    }

    private async ValueTask<AiSandboxMonitoringSnapshot> BuildSnapshotAsync(CancellationToken cancellationToken)
    {
        AiSandboxOptions settings = options.Value.Sandbox;
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        List<string> partialErrors = [];

        if (!settings.IsConfigured)
        {
            return await CreateSnapshotAsync(
                settings,
                "Unconfigured",
                settings.ResolveCapabilities().Inventory.ToString(),
                new AiSandboxQuota(null, null, null, null),
                [],
                partialErrors,
                now,
                cancellationToken).ConfigureAwait(false);
        }

        AiSandboxQuota quota = new(null, null, null, null);
        IReadOnlyList<AiSandboxProviderInstance> providerInstances = [];
        string controlPlaneState = "Unknown";
        AiSandboxCapabilities capabilities = settings.ResolveCapabilities();
        bool inventoryKnown = false;
        using (IServiceScope scope = scopeFactory.CreateScope())
        {
            IAiSandboxLifecycle lifecycle = scope.ServiceProvider.GetRequiredService<IAiSandboxLifecycle>();
            if (capabilities.Quota == AiSandboxSupport.Supported)
            {
                try
                {
                    quota = await lifecycle.DescribeQuotaAsync(cancellationToken).ConfigureAwait(false);
                    controlPlaneState = "Reachable";
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    controlPlaneState = "Unreachable";
                    partialErrors.Add("quota-unavailable");
                    logger.LogWarning(exception, "Sandbox quota read failed for {Deployment}", deployment.Id);
                }
            }

            IAiSandboxInventory? inventory = scope.ServiceProvider.GetService<IAiSandboxInventory>();
            if (capabilities.Inventory == AiSandboxSupport.Supported && inventory is not null)
            {
                try
                {
                    providerInstances = await inventory.ListAsync(cancellationToken).ConfigureAwait(false);
                    inventoryKnown = true;
                    controlPlaneState = "Reachable";
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    controlPlaneState = "Degraded";
                    partialErrors.Add("inventory-unavailable");
                    logger.LogWarning(exception, "Sandbox inventory read failed for {Deployment}", deployment.Id);
                }
            }
            else if (capabilities.Inventory == AiSandboxSupport.Supported)
            {
                controlPlaneState = "Degraded";
                partialErrors.Add("inventory-unavailable");
                logger.LogWarning("Sandbox inventory capability is declared but no adapter is registered for {Deployment}", deployment.Id);
            }
        }

        List<LocalSandbox> localSandboxes = await CollectLocalSandboxesAsync(now, partialErrors, cancellationToken)
            .ConfigureAwait(false);
        List<AiSandboxInstanceDto> instances = Reconcile(settings, providerInstances, localSandboxes, inventoryKnown);
        string inventorySupport = partialErrors.Contains("inventory-unavailable")
            ? AiSandboxSupport.Unknown.ToString()
            : settings.ResolveCapabilities().Inventory.ToString();

        return await CreateSnapshotAsync(
            settings,
            controlPlaneState,
            inventorySupport,
            quota,
            instances,
            partialErrors,
            now,
            cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<List<LocalSandbox>> CollectLocalSandboxesAsync(
        DateTime now,
        List<string> partialErrors,
        CancellationToken cancellationToken)
    {
        List<AppTenantInfo> tenants;
        using (IServiceScope scope = scopeFactory.CreateScope())
        {
            tenants = (await scope.ServiceProvider.GetRequiredService<IMultiTenantStore<AppTenantInfo>>()
                .GetAllAsync().ConfigureAwait(false)).ToList();
        }

        List<LocalSandbox> result = [];
        DateTime metricsFrom = now - MetricsWindow;

        foreach (AppTenantInfo tenant in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using IServiceScope scope = scopeFactory.CreateScope();
                scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>()
                    .MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);
                AiDbContext db = scope.ServiceProvider.GetRequiredService<AiDbContext>();

                List<LeaseRow> leases = await db.AiSandboxLeases.AsNoTracking()
                    .Where(l => l.SandboxId != null && l.Status != AiLeaseStatus.Released)
                    .Select(l => new LeaseRow(
                        l.Id,
                        l.ConversationId,
                        l.Backend,
                        l.SandboxId!,
                        l.Status,
                        l.CreatedAtUtc,
                        l.ExpiresAtUtc,
                        l.LastActivityAtUtc))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);

                if (leases.Count == 0)
                {
                    continue;
                }

                Guid[] leaseIds = leases.Select(l => l.Id).ToArray();
                List<InvocationRow> invocations = await db.AiSandboxInvocations.AsNoTracking()
                    .Where(i => leaseIds.Contains(i.LeaseId) && i.StartedAtUtc >= metricsFrom)
                    .Select(i => new InvocationRow(i.LeaseId, i.DurationMs, i.ArtifactBytes, i.Succeeded))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);

                foreach (LeaseRow lease in leases)
                {
                    InvocationRow[] metrics = invocations.Where(i => i.LeaseId == lease.Id).ToArray();
                    result.Add(new LocalSandbox(
                        tenant.Id,
                        lease,
                        metrics.Length,
                        metrics.Count(i => i.Succeeded),
                        metrics.Length - metrics.Count(i => i.Succeeded),
                        Percentile(metrics.Select(i => i.DurationMs).ToArray(), 0.95),
                        metrics.Sum(i => i.ArtifactBytes)));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                partialErrors.Add($"tenant:{tenant.Id}");
                logger.LogWarning(exception, "Sandbox lease scan failed for tenant {Tenant}", tenant.Id);
            }
        }

        return result;
    }

    private static List<AiSandboxInstanceDto> Reconcile(
        AiSandboxOptions settings,
        IReadOnlyList<AiSandboxProviderInstance> providerInstances,
        IReadOnlyList<LocalSandbox> localSandboxes,
        bool inventoryKnown)
    {
        Dictionary<string, AiSandboxProviderInstance> providerById = providerInstances
            .GroupBy(i => i.InstanceId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        Dictionary<string, LocalSandbox> localById = localSandboxes
            .GroupBy(i => i.Lease.SandboxId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        List<AiSandboxInstanceDto> instances = [];

        foreach (AiSandboxProviderInstance provider in providerById.Values)
        {
            localById.TryGetValue(provider.InstanceId, out LocalSandbox? local);
            instances.Add(Map(provider, local, settings.Backend, settings.Template, local is null ? "VendorOnly" : "Matched"));
        }

        foreach (LocalSandbox local in localSandboxes.Where(i => !providerById.ContainsKey(i.Lease.SandboxId)))
        {
            instances.Add(Map(null, local, settings.Backend, settings.Template, inventoryKnown ? "LeaseOnly" : "Unknown"));
        }

        return instances.OrderByDescending(i => i.CreatedAtUtc ?? DateTime.MinValue).ToList();
    }

    private static AiSandboxInstanceDto Map(
        AiSandboxProviderInstance? provider,
        LocalSandbox? local,
        string? configuredBackend,
        string? configuredTemplate,
        string reconciliationStatus)
    {
        LeaseRow? lease = local?.Lease;
        return new AiSandboxInstanceDto(
            provider?.InstanceId ?? lease!.SandboxId,
            local?.TenantId,
            lease?.ConversationId,
            lease?.Id,
            lease?.Backend ?? configuredBackend ?? "unknown",
            provider?.Template ?? configuredTemplate,
            provider?.Status ?? "Unknown",
            lease?.Status.ToString() ?? "Unknown",
            reconciliationStatus,
            provider?.CreatedAtUtc ?? lease?.CreatedAtUtc,
            provider?.ExpiresAtUtc ?? lease?.ExpiresAtUtc,
            lease?.LastActivityAtUtc,
            local?.InvocationCount ?? 0,
            local?.SucceededCount ?? 0,
            local?.FailedCount ?? 0,
            local?.P95DurationMs ?? 0,
            local?.ArtifactBytes ?? 0);
    }

    private async ValueTask<AiSandboxMonitoringSnapshot> CreateSnapshotAsync(
        AiSandboxOptions settings,
        string controlPlaneState,
        string inventorySupport,
        AiSandboxQuota quota,
        IReadOnlyList<AiSandboxInstanceDto> instances,
        IReadOnlyList<string> partialErrors,
        DateTime now,
        CancellationToken cancellationToken)
    {
        List<AiSandboxJobStatusDto> jobs = [];
        foreach (string jobName in JobNames)
        {
            AiSandboxJobHeartbeat? heartbeat = await store
                .GetHeartbeatAsync(deployment.Id, jobName, cancellationToken)
                .ConfigureAwait(false);
            jobs.Add(MapJob(heartbeat ?? new AiSandboxJobHeartbeat(jobName, null, null, null, null), now));
        }

        AiSandboxMonitoringCountsDto counts = new(
            instances.Count,
            instances.Count(i => i.ProviderStatus == "Running"),
            instances.Count(i => i.ProviderStatus == "Paused" || i.LeaseStatus == "Suspended"),
            instances.Count(i => i.ProviderStatus == "Failed"),
            instances.Count(i => i.ReconciliationStatus == "VendorOnly"),
            instances.Count(i => i.ReconciliationStatus == "LeaseOnly"),
            instances.Count(i => i.ProviderStatus == "Unknown"));

        AiSandboxMonitoringDto summary = new(
            settings.IsConfigured,
            settings.Backend,
            settings.Domain,
            settings.ControlPlaneBase,
            settings.Template,
            controlPlaneState,
            inventorySupport,
            new AiSandboxQuotaDto(
                quota.MaxConcurrentInstances,
                quota.MaxPausedInstances,
                quota.InUse,
                quota.PausedInUse),
            counts,
            jobs,
            partialErrors,
            now,
            false);

        return new AiSandboxMonitoringSnapshot(summary, instances);
    }

    private static AiSandboxJobStatusDto MapJob(AiSandboxJobHeartbeat heartbeat, DateTime now)
    {
        TimeSpan staleAfter = heartbeat.Name == MonitoringJobName ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(10);
        string state;
        if (heartbeat.LastSucceededAtUtc is null)
        {
            state = heartbeat.LastFailedAtUtc is null ? "NeverRun" : "Failed";
        }
        else
        {
            state = now - heartbeat.LastSucceededAtUtc.Value > staleAfter ? "Stale" : "Healthy";
        }
        if (heartbeat.LastFailedAtUtc is { } failed &&
            (heartbeat.LastSucceededAtUtc is null || failed > heartbeat.LastSucceededAtUtc))
        {
            state = "Failed";
        }

        return new AiSandboxJobStatusDto(
            heartbeat.Name,
            state,
            heartbeat.LastStartedAtUtc,
            heartbeat.LastSucceededAtUtc,
            heartbeat.LastFailedAtUtc,
            heartbeat.LastError);
    }

    private static long Percentile(long[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        Array.Sort(sorted);
        int index = Math.Clamp((int)Math.Ceiling(percentile * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[index];
    }

    private sealed record LeaseRow(
        Guid Id,
        Guid ConversationId,
        string Backend,
        string SandboxId,
        AiLeaseStatus Status,
        DateTime CreatedAtUtc,
        DateTime ExpiresAtUtc,
        DateTime? LastActivityAtUtc);

    private sealed record InvocationRow(Guid LeaseId, long DurationMs, long ArtifactBytes, bool Succeeded);

    private sealed record LocalSandbox(
        string TenantId,
        LeaseRow Lease,
        int InvocationCount,
        int SucceededCount,
        int FailedCount,
        long P95DurationMs,
        long ArtifactBytes);
}
