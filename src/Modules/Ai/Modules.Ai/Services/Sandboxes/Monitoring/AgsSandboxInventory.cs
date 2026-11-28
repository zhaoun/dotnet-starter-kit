using System.Globalization;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.Extensions.Options;
using TencentCloud.Ags.V20250920;
using TencentCloud.Ags.V20250920.Models;

namespace FSH.Modules.Ai.Services.Sandboxes.Monitoring;

public sealed class AgsSandboxInventory(IOptions<AiOptions> options, IAiSandboxClientFactory clients)
    : IAiSandboxInventory
{
    public async Task<IReadOnlyList<AiSandboxProviderInstance>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        AiSandboxOptions settings = options.Value.Sandbox;
        AgsClient client = clients.Create(settings);
        List<AiSandboxProviderInstance> instances = [];
        string? nextToken = null;

        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            DescribeSandboxInstanceListResponse response = await client.DescribeSandboxInstanceList(
                new DescribeSandboxInstanceListRequest
                {
                    MaxResults = 100,
                    NextToken = nextToken,
                }).ConfigureAwait(false);

            foreach (SandboxInstance instance in response.InstanceSet ?? [])
            {
                instances.Add(new AiSandboxProviderInstance(
                    instance.InstanceId,
                    instance.ToolName,
                    NormalizeStatus(instance.Status),
                    ParseTimestamp(instance.CreateTime),
                    ParseTimestamp(instance.ExpiresAt)));
            }

            nextToken = response.NextToken;
        } while (!string.IsNullOrWhiteSpace(nextToken));

        return instances;
    }

    private static string NormalizeStatus(string? status) => status?.ToUpperInvariant() switch
    {
        "STARTING" => "Starting",
        "RUNNING" => "Running",
        "PAUSING" => "Pausing",
        "PAUSED" or "SUSPENDED" => "Paused",
        "RESUMING" => "Resuming",
        "STOPPING" => "Stopping",
        "STOPPED" => "Stopped",
        "STOP_FAILED" or "FAILED" => "Failed",
        "RESIZING" => "Resizing",
        _ => "Unknown",
    };

    private static DateTime? ParseTimestamp(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset parsed)
            ? parsed.UtcDateTime
            : null;
}
