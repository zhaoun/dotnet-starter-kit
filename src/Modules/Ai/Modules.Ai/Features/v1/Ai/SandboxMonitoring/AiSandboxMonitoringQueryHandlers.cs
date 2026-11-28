using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;
using FSH.Modules.Ai.Services.Sandboxes.Monitoring;
using Mediator;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.SandboxMonitoring;

public sealed class GetAiSandboxMonitoringQueryHandler(
    IAiSandboxMonitoringStore store,
    IAiSandboxDeploymentIdentity deployment,
    IOptions<AiOptions> options,
    TimeProvider timeProvider)
    : IQueryHandler<GetAiSandboxMonitoringQuery, AiSandboxMonitoringDto>
{
    public async ValueTask<AiSandboxMonitoringDto> Handle(
        GetAiSandboxMonitoringQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        AiSandboxMonitoringSnapshot? snapshot = await store
            .GetAsync(deployment.Id, cancellationToken)
            .ConfigureAwait(false);

        if (snapshot is null)
        {
            AiSandboxOptions settings = options.Value.Sandbox;
            return new AiSandboxMonitoringDto(
                settings.IsConfigured,
                settings.Backend,
                settings.Domain,
                settings.ControlPlaneBase,
                settings.Template,
                settings.IsConfigured ? "Unknown" : "Unconfigured",
                settings.ResolveCapabilities().Inventory.ToString(),
                new AiSandboxQuotaDto(null, null, null, null),
                new AiSandboxMonitoringCountsDto(0, 0, 0, 0, 0, 0, 0),
                [],
                ["snapshot-unavailable"],
                null,
                true);
        }

        bool stale = snapshot.Summary.ObservedAtUtc is not { } observedAt ||
                     timeProvider.GetUtcNow().UtcDateTime - observedAt > TimeSpan.FromMinutes(5);
        return snapshot.Summary with { Stale = stale };
    }
}

public sealed class ListAiSandboxInstancesQueryHandler(
    IAiSandboxMonitoringStore store,
    IAiSandboxDeploymentIdentity deployment)
    : IQueryHandler<ListAiSandboxInstancesQuery, PagedResponse<AiSandboxInstanceDto>>
{
    public async ValueTask<PagedResponse<AiSandboxInstanceDto>> Handle(
        ListAiSandboxInstancesQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        AiSandboxMonitoringSnapshot? snapshot = await store
            .GetAsync(deployment.Id, cancellationToken)
            .ConfigureAwait(false);

        IEnumerable<AiSandboxInstanceDto> items = snapshot?.Instances ?? [];
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            string status = query.Status.Trim();
            items = items.Where(i => string.Equals(i.ProviderStatus, status, StringComparison.OrdinalIgnoreCase)
                || string.Equals(i.LeaseStatus, status, StringComparison.OrdinalIgnoreCase)
                || string.Equals(i.ReconciliationStatus, status, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.TenantId))
        {
            string tenantId = query.TenantId.Trim();
            items = items.Where(i => string.Equals(i.TenantId, tenantId, StringComparison.OrdinalIgnoreCase));
        }

        bool descending = !string.Equals(query.SortDir, "asc", StringComparison.OrdinalIgnoreCase);
        items = query.SortBy?.ToUpperInvariant() switch
        {
            "STATUS" => descending ? items.OrderByDescending(i => i.ProviderStatus) : items.OrderBy(i => i.ProviderStatus),
            "TENANT" => descending ? items.OrderByDescending(i => i.TenantId) : items.OrderBy(i => i.TenantId),
            "EXPIRES" => descending ? items.OrderByDescending(i => i.ExpiresAtUtc) : items.OrderBy(i => i.ExpiresAtUtc),
            _ => descending ? items.OrderByDescending(i => i.CreatedAtUtc) : items.OrderBy(i => i.CreatedAtUtc),
        };

        List<AiSandboxInstanceDto> all = items.ToList();
        int page = Math.Max(query.PageNumber, 1);
        int size = Math.Clamp(query.PageSize, 1, 100);
        int offset = (int)Math.Clamp((long)(page - 1) * size, 0, int.MaxValue);

        return new PagedResponse<AiSandboxInstanceDto>
        {
            Items = all.Skip(offset).Take(size).ToList(),
            PageNumber = page,
            PageSize = size,
            TotalCount = all.Count,
            TotalPages = (int)Math.Ceiling(all.Count / (double)size),
        };
    }
}
