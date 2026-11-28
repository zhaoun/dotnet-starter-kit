using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;

public sealed record GetAiSandboxMonitoringQuery : IQuery<AiSandboxMonitoringDto>;

public sealed record ListAiSandboxInstancesQuery : IQuery<PagedResponse<AiSandboxInstanceDto>>
{
    public string? Status { get; init; }

    public string? TenantId { get; init; }

    public int PageNumber { get; init; } = 1;

    public int PageSize { get; init; } = 20;

    public string? SortBy { get; init; }

    public string? SortDir { get; init; }
}
