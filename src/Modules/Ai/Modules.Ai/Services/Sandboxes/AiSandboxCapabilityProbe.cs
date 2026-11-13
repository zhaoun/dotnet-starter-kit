using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Sandboxes;

/// <summary>Where the probe got to before it stopped, so the operator knows what to fix.</summary>
public enum AiSandboxProbeStatus
{
    /// <summary>The control plane did not answer at all: wrong host, wrong region, or no route.</summary>
    Unreachable = 0,

    /// <summary>Reached the control plane but the key was rejected.</summary>
    Rejected = 1,

    /// <summary>Authenticated, but the template could not be used.</summary>
    TemplateUnusable = 2,

    /// <summary>Create and cleanup both worked.</summary>
    Ready = 3,
}

/// <summary>A capability where what the operator declared and what the vendor reported disagree.</summary>
public sealed record AiSandboxCapabilityGap(string Capability, AiSandboxSupport Declared, AiSandboxSupport Observed);

/// <summary>
/// The outcome of a connection test. Written for a human deciding whether to switch backends, so it
/// carries the diagnosis and the disagreements, not just a boolean.
/// </summary>
public sealed record AiSandboxProbeResult(
    AiSandboxProbeStatus Status,
    IReadOnlyList<string> Diagnostics,
    AiSandboxCapabilities Declared,
    IReadOnlyList<AiSandboxCapabilityGap> Gaps);

/// <summary>
/// Tests a sandbox configuration against the real vendor before it is trusted with a turn.
///
/// The point is the reconciliation: a switch is smooth when the differences are visible here, not
/// discovered mid-run. Only what the data plane can actually prove is marked observed — a capability
/// the probe cannot see stays <see cref="AiSandboxSupport.Unknown"/> rather than being assumed.
/// </summary>
public sealed class AiSandboxCapabilityProbe(
    AiSandboxClient client, IAiSandboxLifecycle lifecycle, IOptions<AiOptions> options)
{
    public async Task<AiSandboxProbeResult> RunAsync(CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);

        AiSandboxOptions settings = options.Value.Sandbox;
        AiSandboxCapabilities declared = settings.ResolveCapabilities();
        List<string> diagnostics = [];

        if (!settings.IsConfigured)
        {
            diagnostics.Add("No sandbox is configured: Backend, Domain, ApiKey and Template must all be set.");
            return new AiSandboxProbeResult(AiSandboxProbeStatus.Unreachable, diagnostics, declared, []);
        }

        AiSandbox? sandbox;
        try
        {
            sandbox = await client.CreateAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            diagnostics.Add(Diagnose(ex));
            return new AiSandboxProbeResult(Classify(ex), diagnostics, declared, []);
        }

        try
        {
            diagnostics.Add($"Created sandbox {sandbox.SandboxId} from template '{settings.Template}'.");
            diagnostics.Add($"Sandbox reports domain '{sandbox.Domain}', envd '{sandbox.EnvdVersion}'.");
            diagnostics.AddRange(await DescribeQuotaAsync(cancellationToken).ConfigureAwait(false));

            // Everything below is what the data plane can prove. Capabilities it cannot see stay
            // unknown; that is the honest answer, not a gap to paper over.
            AiSandboxCapabilities observed = new()
            {
                Pause = AiSandboxSupport.Unknown,
                Snapshot = AiSandboxSupport.Unknown,
                StorageMounts = AiSandboxSupport.Unknown,
                Persistent = AiSandboxSupport.Unknown,
            };

            return new AiSandboxProbeResult(
                AiSandboxProbeStatus.Ready,
                diagnostics,
                declared,
                Gaps(declared, observed));
        }
        finally
        {
            await client.KillAsync(sandbox.SandboxId, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The ceilings the lease gate depends on. Quota is a management-plane answer, so the connection
    /// test is the one place an operator can see whether the numbers exist at all — an account that
    /// publishes none is not unlimited, it just leaves nothing to gate on.
    /// </summary>
    private async Task<IReadOnlyList<string>> DescribeQuotaAsync(CancellationToken cancellationToken)
    {
        AiSandboxQuota quota;
        try
        {
            quota = await lifecycle.DescribeQuotaAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return [$"Quota could not be read: {ex.Message}"];
        }

        return
        [
            quota.MaxConcurrentInstances is { } running
                ? $"Concurrent sandboxes: {Number(quota.InUse)} in use of {Number(running)}."
                : "The vendor publishes no concurrent-sandbox ceiling; the create gate has nothing to enforce.",
            quota.MaxPausedInstances is { } parked
                ? $"Paused sandboxes: {Number(quota.PausedInUse)} in use of {Number(parked)}."
                : "The vendor publishes no paused-sandbox ceiling; parking is bounded by the retention window only.",
        ];
    }

    private static string Number(long? value) =>
        value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";

    private static IReadOnlyList<AiSandboxCapabilityGap> Gaps(
        AiSandboxCapabilities declared, AiSandboxCapabilities observed)
    {
        List<AiSandboxCapabilityGap> gaps = [];
        Add(gaps, nameof(declared.Pause), declared.Pause, observed.Pause);
        Add(gaps, nameof(declared.Snapshot), declared.Snapshot, observed.Snapshot);
        Add(gaps, nameof(declared.StorageMounts), declared.StorageMounts, observed.StorageMounts);
        Add(gaps, nameof(declared.Persistent), declared.Persistent, observed.Persistent);
        return gaps;

        static void Add(
            List<AiSandboxCapabilityGap> target,
            string name,
            AiSandboxSupport expected,
            AiSandboxSupport actual)
        {
            if (expected != actual)
            {
                target.Add(new AiSandboxCapabilityGap(name, expected, actual));
            }
        }
    }

    // Classified on the HTTP status, never on message text: vendors word their errors differently and
    // a missing substring must not turn "your key is wrong" into "the host is unreachable".
    private static AiSandboxProbeStatus Classify(Exception ex) =>
        StatusOf(ex) switch
        {
            401 or 403 => AiSandboxProbeStatus.Rejected,
            404 or 400 => AiSandboxProbeStatus.TemplateUnusable,
            _ => AiSandboxProbeStatus.Unreachable,
        };

    private static int? StatusOf(Exception ex) =>
        ex is HttpRequestException http ? (int?)http.StatusCode : null;

    private static string Diagnose(Exception ex) =>
        ex switch
        {
            HttpRequestException http => http.StatusCode is { } code
                ? $"The vendor answered {(int)code}: {http.Message}"
                : $"The control plane could not be reached: {http.Message}",
            TaskCanceledException => "The control plane did not answer before the timeout.",
            _ => $"Unexpected failure while testing the sandbox: {ex.Message}",
        };
}