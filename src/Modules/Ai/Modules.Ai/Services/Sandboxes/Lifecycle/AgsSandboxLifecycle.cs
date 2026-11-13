using System.Globalization;
using Microsoft.Extensions.Options;
using TencentCloud.Ags.V20250920;
using TencentCloud.Ags.V20250920.Models;
using TencentCloud.Common;
using TencentCloud.Common.Profile;

namespace FSH.Modules.Ai.Services.Sandboxes.Lifecycle;

/// <summary>
/// The Tencent AGS management plane: lifecycle, quota and suspension. TC3-signed, which is a
/// different credential from the data plane's API key — the two are separate on purpose.
///
/// Written against the vendor's own product API rather than an E2B-shaped one, because that is where
/// quota and pause actually live.
/// </summary>
public sealed class AgsSandboxLifecycle(IOptions<AiOptions> options, IAiSandboxClientFactory clients)
    : IAiSandboxLifecycle
{
    private AiSandboxOptions Settings => options.Value.Sandbox;

    public async Task<AiSandboxHandle> StartAsync(
        string templateName, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateName);

        AgsClient client = clients.Create(Settings);

        // Field and value must agree in kind: the vendor resolves ToolName against names and ToolId
        // against ids, and rejects the mismatch with "Sandbox tool ... not found" — which reads like
        // the tool is missing when it is actually the field that is wrong.
        StartSandboxInstanceResponse response = await client.StartSandboxInstance(
            new StartSandboxInstanceRequest
            {
                ToolName = templateName,
                Timeout = $"{Settings.SandboxTimeoutSeconds}s",
            }).ConfigureAwait(false);

        string instanceId = response.Instance.InstanceId;

        // The management plane mints the execution credential separately; the handle carries both so
        // the caller never has to know which plane produced what.
        AcquireSandboxInstanceTokenResponse token = await client.AcquireSandboxInstanceToken(
            new AcquireSandboxInstanceTokenRequest { InstanceId = instanceId }).ConfigureAwait(false);

        return new AiSandboxHandle(
            instanceId,
            Settings.Domain?.Trim(),
            DateTimeOffset.UtcNow.Add(lifetime),
            token.Token,
            string.Empty);
    }

    /// <summary>
    /// AGS has no "extend" call: a sandbox lives until it is stopped, so renewal is a no-op here and
    /// the reaper owns the ending. Marked as such rather than faked with a start.
    /// </summary>
    public Task RenewAsync(
        string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public async Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        AgsClient client = clients.Create(Settings);
        await client.StopSandboxInstance(
            new StopSandboxInstanceRequest { InstanceId = instanceId }).ConfigureAwait(false);
    }

    public async Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default)
    {
        AgsClient client = clients.Create(Settings);
        DescribeQuotaOverviewResponse response = await client.DescribeQuotaOverview(
            new DescribeQuotaOverviewRequest()).ConfigureAwait(false);

        // The vendor splits ceiling from usage into two QuotaResourceInfo values; a null ceiling
        // means the account publishes none, which is not the same as unlimited.
        QuotaResourceInfo? ceiling = response.AccountQuotaOverview?.Quota;
        QuotaResourceInfo? usage = response.AccountQuotaOverview?.Usage;

        return new AiSandboxQuota(
            ceiling?.SandboxInstances,
            ceiling?.PausedInstances,
            usage?.SandboxInstances,
            usage?.PausedInstances);
    }

    public async Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        AgsClient client = clients.Create(Settings);
        await client.PauseSandboxInstance(
            new PauseSandboxInstanceRequest { InstanceId = instanceId }).ConfigureAwait(false);
    }

    public async Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        AgsClient client = clients.Create(Settings);
        await client.ResumeSandboxInstance(
            new ResumeSandboxInstanceRequest { InstanceId = instanceId }).ConfigureAwait(false);
    }
}

/// <summary>
/// Builds the management-plane client. Kept behind this so the vendor SDK's construction does not
/// spread, and so a test can stand in without a real credential.
/// </summary>
public interface IAiSandboxClientFactory
{
    AgsClient Create(AiSandboxOptions settings);
}

public sealed class AgsClientFactory : IAiSandboxClientFactory
{
    public AgsClient Create(AiSandboxOptions settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.SecretId);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.SecretKey);

        Credential credential = new()
        {
            SecretId = settings.SecretId.Trim(),
            SecretKey = settings.SecretKey.Trim(),
        };

        return new AgsClient(credential, settings.Region, new ClientProfile());
    }
}