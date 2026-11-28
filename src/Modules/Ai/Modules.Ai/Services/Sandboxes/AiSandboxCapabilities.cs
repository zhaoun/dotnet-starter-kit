namespace FSH.Modules.Ai.Services.Sandboxes;

/// <summary>
/// The effective capability picture for a sandbox backend, resolved once at startup.
///
/// Capability differences are <b>data</b>, not behaviour: encoding them as interface methods would
/// only produce empty implementations and hide the reason from the operator. Anything unknown stays
/// <see cref="AiSandboxSupport.Unknown"/> and is reported, never assumed.
/// </summary>
public sealed class AiSandboxCapabilities
{
    public AiSandboxSupport Pause { get; init; }

    public AiSandboxSupport Snapshot { get; init; }

    public AiSandboxSupport StorageMounts { get; init; }

    public AiSandboxSupport Persistent { get; init; }

    public AiSandboxSupport Inventory { get; init; }

    public AiSandboxSupport Quota { get; init; }

    /// <summary>Account ceiling on concurrent sandboxes, null when the vendor publishes none.</summary>
    public long? MaxConcurrentInstances { get; init; }

    /// <summary>Longest run one sandbox accepts, null when the vendor publishes none.</summary>
    public long? MaxTimeoutSeconds { get; init; }

    /// <summary>
    /// What is known about a backend without contacting it. These are defaults an operator can
    /// override, not guarantees — the source is recorded per field so a wrong guess is visible.
    /// </summary>
    public static AiSandboxCapabilities ForBackend(string? backend)
    {
        string id = backend?.Trim() ?? string.Empty;

        if (string.Equals(id, AiSandboxOptions.AgsxBackend, StringComparison.OrdinalIgnoreCase))
        {
            // AGSX: PauseSandboxInstance / ResumeSandboxInstance / CreateSandboxSnapshot are in the
            // published API list, and CreateSandboxTool takes StorageMounts. Timeout defaults to 300s.
            return new AiSandboxCapabilities
            {
                Pause = AiSandboxSupport.Supported,
                Snapshot = AiSandboxSupport.Supported,
                StorageMounts = AiSandboxSupport.Supported,
                Persistent = AiSandboxSupport.Unknown,
                Inventory = AiSandboxSupport.Supported,
                Quota = AiSandboxSupport.Supported,
                MaxTimeoutSeconds = 300,
            };
        }

        if (string.Equals(id, AiSandboxOptions.FcBackend, StringComparison.OrdinalIgnoreCase))
        {
            // Aliyun FC answered 403 on pause in a real run, so leases there must be kept alive or
            // reaped rather than suspended.
            return new AiSandboxCapabilities
            {
                Pause = AiSandboxSupport.Absent,
                Snapshot = AiSandboxSupport.Unknown,
                StorageMounts = AiSandboxSupport.Unknown,
                Persistent = AiSandboxSupport.Unknown,
            };
        }

        if (string.Equals(id, AiSandboxOptions.CubeBackend, StringComparison.OrdinalIgnoreCase))
        {
            // Self-hosted CubeSandbox has no published profile; everything is operator-declared.
            return new AiSandboxCapabilities
            {
                Pause = AiSandboxSupport.Unknown,
                Snapshot = AiSandboxSupport.Unknown,
                StorageMounts = AiSandboxSupport.Unknown,
                Persistent = AiSandboxSupport.Unknown,
            };
        }

        return new AiSandboxCapabilities();
    }
}