using FSH.Modules.Ai.Contracts.Dtos;

namespace FSH.Modules.Ai.Services.Sandboxes.Monitoring;

public sealed record AiSandboxMonitoringSnapshot(
    AiSandboxMonitoringDto Summary,
    IReadOnlyList<AiSandboxInstanceDto> Instances);

public sealed record AiSandboxJobHeartbeat(
    string Name,
    DateTime? LastStartedAtUtc,
    DateTime? LastSucceededAtUtc,
    DateTime? LastFailedAtUtc,
    string? LastError);
