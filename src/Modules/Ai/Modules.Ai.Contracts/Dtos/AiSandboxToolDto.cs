namespace FSH.Modules.Ai.Contracts.Dtos;

public sealed record AiSandboxPortDto(
    string Name,
    long Port,
    string Protocol);

public sealed record AiSandboxProbeDto(
    string Path,
    long Port,
    string Scheme,
    long ReadyTimeoutMs,
    long ProbeTimeoutMs,
    long ProbePeriodMs,
    long SuccessThreshold,
    long FailureThreshold);

public sealed record AiSandboxToolDto(
    string ToolId,
    string ToolName,
    string ToolType,
    string Status,
    string? StatusReason,
    string? Description,
    long? DefaultTimeoutSeconds,
    string? NetworkMode,
    string? Image,
    string? ImageRegistryType,
    string? Command,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string> Environment,
    string? Cpu,
    string? Memory,
    string? Storage,
    bool Persistent,
    string? RoleArn,
    IReadOnlyList<AiSandboxPortDto> Ports,
    AiSandboxProbeDto? Probe,
    IReadOnlyDictionary<string, string> Tags,
    DateTimeOffset? CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    bool IsConfigured);
