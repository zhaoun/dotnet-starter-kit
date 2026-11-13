namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// Deployment-level view of the sandbox an agent's file tools run in. Not per-tenant and not
/// per-conversation: the operator configures one sandbox and every turn shares it.
/// </summary>
public sealed record AiSandboxStatusDto(
    bool Configured,
    string? Backend,
    string? Domain,
    string? ApiUrl,
    string? Template,
    AiSandboxCapabilitiesDto Capabilities);

/// <summary>
/// One capability and its three-state verdict. The wire carries the state only: the consequence of a
/// degradation is product copy and belongs in the client's catalog, not in a server string.
/// </summary>
public sealed record AiSandboxCapabilityDto(string Name, string Support);

public sealed record AiSandboxCapabilitiesDto(
    IReadOnlyList<AiSandboxCapabilityDto> Items,
    long? MaxConcurrentInstances,
    long? MaxTimeoutSeconds);

/// <summary>What a connection test found, written for a human deciding whether to switch backends.</summary>
public sealed record AiSandboxProbeResultDto(
    string Status,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<AiSandboxCapabilityGapDto> Gaps);

public sealed record AiSandboxCapabilityGapDto(string Capability, string Declared, string Observed);