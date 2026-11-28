using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiPlatformUsage;

/// <summary>
/// Platform-wide token spend for an operator holding <c>Ai.MonitorPlatform</c>. Unlike the tenant-facing
/// <c>GetAiUsage</c>, this drops the ambient tenant filter on purpose to aggregate every tenant's
/// ledger. <c>AiTokenUsage</c> is not soft-deletable, so ignoring the filter removes only the tenant
/// scope. The window is capped by the validator; rows are projected to scalars and grouped in memory
/// so the aggregation does not depend on provider-specific SQL translation.
/// </summary>
public sealed class GetAiPlatformUsageQueryHandler(AiDbContext dbContext, TimeProvider timeProvider)
    : IQueryHandler<GetAiPlatformUsageQuery, AiPlatformUsageDto>
{
    /// <summary>Window used when the caller supplies neither bound.</summary>
    internal const int DefaultWindowDays = 30;

    public async ValueTask<AiPlatformUsageDto> Handle(GetAiPlatformUsageQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        DateTime to = query.ToUtc ?? timeProvider.GetUtcNow().UtcDateTime;
        DateTime from = query.FromUtc ?? to.AddDays(-DefaultWindowDays);

        var rows = await dbContext.AiTokenUsages
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.OccurredAtUtc >= from && u.OccurredAtUtc <= to)
            .Select(u => new { u.Model, u.InputTokens, u.OutputTokens, u.CachedReadTokens, u.OccurredAtUtc })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        List<AiUsageByModelDto> byModel = rows
            .GroupBy(r => r.Model, StringComparer.Ordinal)
            .Select(g => new AiUsageByModelDto(
                g.Key,
                g.Sum(r => (long)r.InputTokens),
                g.Sum(r => (long)r.OutputTokens),
                g.Sum(r => (long)r.CachedReadTokens),
                g.Count()))
            .OrderBy(m => m.Model, StringComparer.Ordinal)
            .ToList();

        List<AiUsageByDayDto> byDay = rows
            .GroupBy(r => r.OccurredAtUtc.Date)
            .Select(g => new AiUsageByDayDto(
                g.Key,
                g.Sum(r => (long)r.InputTokens),
                g.Sum(r => (long)r.OutputTokens),
                g.Sum(r => (long)r.CachedReadTokens),
                g.Count()))
            .OrderBy(d => d.Date)
            .ToList();

        return new AiPlatformUsageDto(
            from,
            to,
            byModel.Sum(m => m.InputTokens),
            byModel.Sum(m => m.OutputTokens),
            byModel.Sum(m => m.CachedReadTokens),
            byModel,
            byDay);
    }
}