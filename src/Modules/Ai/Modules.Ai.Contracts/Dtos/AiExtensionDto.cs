namespace FSH.Modules.Ai.Contracts.Dtos;

public sealed record AiExtensionCapabilityDto(
    string Id,
    string Kind,
    IReadOnlyList<string> Triggers,
    IReadOnlyList<string> Inputs,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<string> Environment,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Tools,
    string Skill,
    IReadOnlyList<string> Scripts,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Validation,
    string Recovery,
    string Autonomy);

public sealed record AiExtensionDto(
    string Id,
    string Name,
    string Version,
    string Description,
    bool Enabled,
    bool BuiltIn,
    string Fingerprint,
    IReadOnlyList<AiExtensionCapabilityDto> Capabilities,
    DateTime? UpdatedAtUtc);
