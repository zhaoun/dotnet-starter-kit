namespace FSH.Modules.Ai.Services.Agent.Extensions;

public sealed record AiExtensionManifest(
    string Id,
    string Name,
    string Version,
    string Description,
    bool EnabledByDefault,
    IReadOnlyList<AiCapabilityContract> Capabilities);
