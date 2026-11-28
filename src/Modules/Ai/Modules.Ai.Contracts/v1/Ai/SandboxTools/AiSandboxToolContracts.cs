using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai.SandboxTools;

public sealed record ListAiSandboxToolsQuery : IQuery<PagedResponse<AiSandboxToolDto>>, IPagedQuery
{
    public string? Search { get; init; }

    public string? ToolType { get; init; }

    public int? PageNumber { get; set; } = 1;

    public int? PageSize { get; set; } = 20;

    public string? Sort { get; set; }
}

public sealed record CreateAiSandboxToolCommand(
    string ToolName,
    string ToolType,
    string? Description,
    int? DefaultTimeoutSeconds,
    string NetworkMode,
    string? Image,
    string? ImageRegistryType,
    string? Command,
    IReadOnlyList<string>? Args,
    IReadOnlyDictionary<string, string>? Environment,
    string? Cpu,
    string? Memory,
    string? Storage,
    bool Persistent,
    string? RoleArn,
    IReadOnlyList<AiSandboxPortDto>? Ports,
    AiSandboxProbeDto? Probe,
    IReadOnlyDictionary<string, string>? Tags) : ICommand<AiSandboxToolDto>;

public sealed record UpdateAiSandboxToolCommand(
    string? Description,
    string? NetworkMode,
    string? Image,
    string? ImageRegistryType,
    string? Command,
    IReadOnlyList<string>? Args,
    IReadOnlyDictionary<string, string>? Environment,
    string? Cpu,
    string? Memory,
    string? Storage,
    IReadOnlyList<AiSandboxPortDto>? Ports,
    AiSandboxProbeDto? Probe,
    IReadOnlyDictionary<string, string>? Tags) : ICommand<AiSandboxToolDto>
{
    public string ToolId { get; init; } = string.Empty;
}

public sealed record DeleteAiSandboxToolCommand(string ToolId) : ICommand<bool>;
