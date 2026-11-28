
namespace FSH.Modules.Ai.Services.Sandboxes.Lifecycle;

/// <summary>
/// The lifecycle over the E2B-shaped data plane, which is the part vendors genuinely share. A
/// vendor whose control plane is its own product API gets its own adapter here; that is where the
/// authentication and the quota call belong, not in the tools.
/// </summary>
public sealed class SandboxLifecycle(AiSandboxClient client) : IAiSandboxLifecycle
{
    public async Task<AiSandboxHandle> StartAsync(
        string templateName, TimeSpan lifetime, string clientToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateName);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientToken);

        AiSandbox sandbox = await client.CreateAsync(cancellationToken).ConfigureAwait(false);
        return new AiSandboxHandle(
            sandbox.SandboxId,
            sandbox.Domain,
            DateTimeOffset.UtcNow.Add(lifetime),
            sandbox.EnvdAccessToken,
            sandbox.EnvdVersion);
    }

    public Task RenewAsync(
        string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        // A backend with a lower ceiling ends the sandbox sooner; the caller learns that from the
        // handle it holds rather than from a silent truncation here.
        return client.RenewAsync(instanceId, lifetime, cancellationToken);
    }

    public Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return client.KillAsync(instanceId, cancellationToken);
    }

    /// <summary>
    /// The data plane cannot see account quota, so every field is null. That is "unknown", not
    /// "unlimited": a caller that needs a real number must use the vendor's control-plane adapter.
    /// </summary>
    public Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new AiSandboxQuota(null, null, null, null));

    /// <summary>
    /// The data plane has no suspend. Called only where the capability says it is supported, which is
    /// never true for this backend — so this is an honest "you should not be here", not a silent no-op
    /// pretending the sandbox was paused and still costing money.
    /// </summary>
    public Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This sandbox backend cannot suspend an instance.");

    public Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This sandbox backend cannot resume an instance.");
}