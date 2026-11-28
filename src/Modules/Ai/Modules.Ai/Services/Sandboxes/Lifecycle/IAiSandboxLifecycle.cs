namespace FSH.Modules.Ai.Services.Sandboxes.Lifecycle;

/// <summary>
/// A running sandbox as the caller sees it, with no vendor vocabulary in it. The credential is here
/// because the execution hop needs it and only the lifecycle that created the sandbox can mint it.
/// </summary>
public sealed record AiSandboxHandle(
    string InstanceId,
    string? Domain,
    DateTimeOffset ExpiresAt,
    string? EnvdToken = null,
    string EnvdVersion = "");

/// <summary>
/// Account ceilings and current usage. Null means the backend does not publish that number — never
/// zero, which would read as "nothing in use".
/// </summary>
public sealed record AiSandboxQuota(long? MaxConcurrentInstances, long? MaxPausedInstances, long? InUse, long? PausedInUse);

/// <summary>
/// The control plane, in intent words.
///
/// Narrow on purpose: it holds the operations the lease state machine needs and nothing else.
///
/// <see cref="SuspendAsync"/> and <see cref="ResumeAsync"/> are here because the lease now has a real
/// call site for them, not as a gesture towards every vendor. They are still capability-gated — the
/// caller checks <see cref="AiSandboxCapabilities.Pause"/> first — and an implementation for a
/// backend that cannot suspend says so rather than quietly doing nothing. Vendor-only features
/// (Tencent session spaces, Aliyun extensions) never appear here.
/// </summary>
public interface IAiSandboxLifecycle
{
    /// <summary>Start a sandbox from <paramref name="templateName"/> and return its handle.</summary>
    Task<AiSandboxHandle> StartAsync(
        string templateName, TimeSpan lifetime, string clientToken, CancellationToken cancellationToken = default);

    /// <summary>Extend a sandbox's lifetime. The vendor's renewal ceiling still applies.</summary>
    Task RenewAsync(
        string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>Release a sandbox. Idempotent: releasing something already gone is not an error.</summary>
    Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default);

    /// <summary>Account quota. Fields the backend does not publish stay null.</summary>
    Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Suspend a sandbox so an idle one stops costing compute. Call only where
    /// <see cref="AiSandboxCapabilities.Pause"/> is <see cref="AiSandboxSupport.Supported"/>.
    /// </summary>
    Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default);

    /// <summary>Bring a suspended sandbox back, keeping its workspace.</summary>
    Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default);
}