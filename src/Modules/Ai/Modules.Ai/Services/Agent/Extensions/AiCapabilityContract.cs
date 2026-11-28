namespace FSH.Modules.Ai.Services.Agent.Extensions;

public sealed record AiCapabilityTriggers(
    IReadOnlyList<string> FileExtensions,
    IReadOnlyList<string> MimeTypes,
    IReadOnlyList<string> Intents);

public sealed record AiCapabilityInput(string Name, string Type, bool Required);

public sealed record AiCapabilityOutput(string Type, string Destination, bool RequiresApproval);

public sealed record AiCapabilityEnvironment(
    string Execution,
    string Runtime,
    IReadOnlyList<string> Packages,
    string Network);

public sealed record AiCapabilityRecovery(
    string FallbackTool,
    int MaxAutomaticRetries,
    bool PreserveOriginal);

public sealed record AiCapabilityAutonomy(
    bool AllowDeviation,
    IReadOnlyList<string> AllowedDeviations,
    IReadOnlyList<string> ForbiddenDeviations);

public sealed record AiCapabilityContract(
    string Id,
    string Kind,
    AiCapabilityTriggers Triggers,
    IReadOnlyList<AiCapabilityInput> Inputs,
    IReadOnlyList<AiCapabilityOutput> Outputs,
    AiCapabilityEnvironment Environment,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Tools,
    string Skill,
    IReadOnlyList<string> Scripts,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Validation,
    AiCapabilityRecovery Recovery,
    AiCapabilityAutonomy Autonomy);
