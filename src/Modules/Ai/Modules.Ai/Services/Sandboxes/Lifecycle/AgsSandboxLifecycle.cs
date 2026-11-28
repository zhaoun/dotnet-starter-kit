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
/// </summary>
public sealed class AgsSandboxLifecycle(IOptions<AiOptions> options, IAiSandboxClientFactory clients)
    : IAiSandboxLifecycle
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(60);

    private AiSandboxOptions Settings => options.Value.Sandbox;

    public async Task<AiSandboxHandle> StartAsync(
        string templateName, TimeSpan lifetime, string clientToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateName);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientToken);
        if (clientToken.Length > 64)
        {
            throw new ArgumentException("The sandbox idempotency token cannot exceed 64 characters.", nameof(clientToken));
        }

        cancellationToken.ThrowIfCancellationRequested();
        AgsClient client = clients.Create(Settings);
        StartSandboxInstanceResponse response = await client.StartSandboxInstance(
            new StartSandboxInstanceRequest
            {
                ToolName = templateName,
                Timeout = FormatTimeout(lifetime),
                ClientToken = clientToken,
            }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        string instanceId = response.Instance.InstanceId;
        try
        {
            AcquireSandboxInstanceTokenResponse token = await client.AcquireSandboxInstanceToken(
                new AcquireSandboxInstanceTokenRequest { InstanceId = instanceId }).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new AiSandboxHandle(
                instanceId,
                Settings.Domain?.Trim(),
                DateTimeOffset.UtcNow.Add(lifetime),
                token.Token,
                string.Empty);
        }
        catch
        {
            await TryStopAsync(client, instanceId).ConfigureAwait(false);
            throw;
        }
    }

    public async Task RenewAsync(
        string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        cancellationToken.ThrowIfCancellationRequested();
        AgsClient client = clients.Create(Settings);
        await client.UpdateSandboxInstance(
            new UpdateSandboxInstanceRequest
            {
                InstanceId = instanceId,
                Timeout = FormatTimeout(lifetime),
            }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public async Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        cancellationToken.ThrowIfCancellationRequested();
        AgsClient client = clients.Create(Settings);
        string? status = await GetStatusAsync(client, instanceId, cancellationToken).ConfigureAwait(false);
        if (string.Equals(status, "STOPPED", StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(status, "STOPPING", StringComparison.Ordinal))
        {
            try
            {
                await client.StopSandboxInstance(
                    new StopSandboxInstanceRequest { InstanceId = instanceId }).ConfigureAwait(false);
            }
            catch (TencentCloudSDKException ex) when (IsResourceNotFound(ex))
            {
                return;
            }
            catch (TencentCloudSDKException ex) when (IsRequestInProgress(ex))
            {
                // Another accepted stop is already moving the instance to STOPPED.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await WaitForStatusAsync(client, instanceId, "STOPPED", cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AgsClient client = clients.Create(Settings);
        DescribeQuotaOverviewResponse response = await client.DescribeQuotaOverview(
            new DescribeQuotaOverviewRequest()).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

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
        cancellationToken.ThrowIfCancellationRequested();
        AgsClient client = clients.Create(Settings);
        string? status = await GetStatusAsync(client, instanceId, cancellationToken).ConfigureAwait(false);
        if (string.Equals(status, "PAUSED", StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(status, "PAUSING", StringComparison.Ordinal))
        {
            await client.PauseSandboxInstance(
                new PauseSandboxInstanceRequest { InstanceId = instanceId }).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await WaitForStatusAsync(client, instanceId, "PAUSED", cancellationToken).ConfigureAwait(false);
    }

    public async Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        cancellationToken.ThrowIfCancellationRequested();
        AgsClient client = clients.Create(Settings);
        string? status = await GetStatusAsync(client, instanceId, cancellationToken).ConfigureAwait(false);
        if (string.Equals(status, "RUNNING", StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(status, "RESUMING", StringComparison.Ordinal))
        {
            await client.ResumeSandboxInstance(
                new ResumeSandboxInstanceRequest { InstanceId = instanceId }).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await WaitForStatusAsync(client, instanceId, "RUNNING", cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> GetStatusAsync(
        AgsClient client, string instanceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            DescribeSandboxInstancesResponse response = await client.DescribeSandboxInstances(
                new DescribeSandboxInstancesRequest { InstanceIds = [instanceId] }).ConfigureAwait(false);
            SandboxInstance? instance = response.InstanceSet?.FirstOrDefault(x =>
                string.Equals(x.InstanceId, instanceId, StringComparison.Ordinal));
            return instance?.Status?.ToUpperInvariant();
        }
        catch (TencentCloudSDKException ex) when (IsResourceNotFound(ex))
        {
            return null;
        }
    }

    private static async Task WaitForStatusAsync(
        AgsClient client, string instanceId, string targetStatus, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow.Add(PollTimeout);
        while (DateTime.UtcNow < deadline)
        {
            string? status = await GetStatusAsync(client, instanceId, cancellationToken).ConfigureAwait(false);
            if (status is null && string.Equals(targetStatus, "STOPPED", StringComparison.Ordinal))
            {
                return;
            }

            if (status is null)
            {
                throw new InvalidOperationException($"Sandbox {instanceId} no longer exists while waiting for {targetStatus}.");
            }

            if (string.Equals(status, targetStatus, StringComparison.Ordinal))
            {
                return;
            }

            if (status is "STOP_FAILED" or "FAILED")
            {
                throw new InvalidOperationException($"Sandbox {instanceId} entered {status} while waiting for {targetStatus}.");
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"Sandbox {instanceId} did not reach {targetStatus} within {PollTimeout.TotalSeconds} seconds.");
    }

    private static async Task TryStopAsync(AgsClient client, string instanceId)
    {
        try
        {
            await client.StopSandboxInstance(
                new StopSandboxInstanceRequest { InstanceId = instanceId }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The start token remains stable on the pending lease, so a later retry is idempotent.
        }
    }

    private static string FormatTimeout(TimeSpan lifetime)
    {
        long seconds = (long)Math.Ceiling(lifetime.TotalSeconds);
        if (seconds is < 300 or > 86400)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Sandbox lifetime must be between 300 seconds and 24 hours for the configured template.");
        }

        return seconds.ToString(CultureInfo.InvariantCulture) + "s";
    }

    private static bool IsResourceNotFound(TencentCloudSDKException exception) =>
        string.Equals(exception.ErrorCode, "ResourceNotFound.SandboxInstance", StringComparison.Ordinal);

    private static bool IsRequestInProgress(TencentCloudSDKException exception) =>
        exception.ErrorCode is "FailedOperation.RequestInProgress" or "FailedOperation.DuplicateRequest";
}

/// <summary>
/// Builds the management-plane client. Kept behind this so the vendor's SDK construction does not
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
