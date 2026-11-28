using FSH.Framework.Caching;
using Microsoft.Extensions.Caching.Hybrid;

namespace FSH.Modules.Ai.Services.Sandboxes.Monitoring;

public interface IAiSandboxMonitoringStore
{
    ValueTask<AiSandboxMonitoringSnapshot?> GetAsync(string deploymentId, CancellationToken cancellationToken = default);

    ValueTask SetAsync(
        string deploymentId,
        AiSandboxMonitoringSnapshot snapshot,
        CancellationToken cancellationToken = default);

    ValueTask<AiSandboxJobHeartbeat?> GetHeartbeatAsync(
        string deploymentId,
        string jobName,
        CancellationToken cancellationToken = default);

    ValueTask SetHeartbeatAsync(
        string deploymentId,
        AiSandboxJobHeartbeat heartbeat,
        CancellationToken cancellationToken = default);
}

public sealed class AiSandboxMonitoringStore(HybridCache cache) : IAiSandboxMonitoringStore
{
    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan HeartbeatLifetime = TimeSpan.FromHours(1);

    public ValueTask<AiSandboxMonitoringSnapshot?> GetAsync(
        string deploymentId,
        CancellationToken cancellationToken = default) =>
        cache.GetOrCreateAsync(
            CacheKeys.AiSandboxMonitoringSnapshot(deploymentId),
            _ => ValueTask.FromResult<AiSandboxMonitoringSnapshot?>(null),
            cancellationToken: cancellationToken);

    public ValueTask SetAsync(
        string deploymentId,
        AiSandboxMonitoringSnapshot snapshot,
        CancellationToken cancellationToken = default) =>
        cache.SetAsync(
            CacheKeys.AiSandboxMonitoringSnapshot(deploymentId),
            snapshot,
            new HybridCacheEntryOptions { Expiration = SnapshotLifetime },
            cancellationToken: cancellationToken);

    public ValueTask<AiSandboxJobHeartbeat?> GetHeartbeatAsync(
        string deploymentId,
        string jobName,
        CancellationToken cancellationToken = default) =>
        cache.GetOrCreateAsync(
            CacheKeys.AiSandboxJobHeartbeat(deploymentId, jobName),
            _ => ValueTask.FromResult<AiSandboxJobHeartbeat?>(null),
            cancellationToken: cancellationToken);

    public ValueTask SetHeartbeatAsync(
        string deploymentId,
        AiSandboxJobHeartbeat heartbeat,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deploymentId);
        ArgumentNullException.ThrowIfNull(heartbeat);
        return cache.SetAsync(
            CacheKeys.AiSandboxJobHeartbeat(deploymentId, heartbeat.Name),
            heartbeat,
            new HybridCacheEntryOptions { Expiration = HeartbeatLifetime },
            cancellationToken: cancellationToken);
    }
}
