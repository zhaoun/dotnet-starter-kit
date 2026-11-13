using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiUsage;

public sealed class GetAiUsageQueryHandler(AiDbContext dbContext, TimeProvider timeProvider)
    : IQueryHandler<GetAiUsageQuery, AiUsageDto>
{
    /// <summary>Window used when the caller supplies neither bound.</summary>
    internal const int DefaultWindowDays = 30;

    public async ValueTask<AiUsageDto> Handle(GetAiUsageQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(timeProvider);

        DateTime to = query.ToUtc ?? timeProvider.GetUtcNow().UtcDateTime;
        DateTime from = query.FromUtc ?? to.AddDays(-DefaultWindowDays);

        // Tenant isolation comes from BaseDbContext's default query filter, so this scans the current
        // tenant's ledger only without saying so.
        var rows = await dbContext.AiTokenUsages
            .AsNoTracking()
            .Where(u => u.OccurredAtUtc >= from && u.OccurredAtUtc <= to)
            .GroupBy(u => u.Model)
            .Select(g => new
            {
                Model = g.Key,
                InputTokens = g.Sum(u => (long)u.InputTokens),
                OutputTokens = g.Sum(u => (long)u.OutputTokens),
                CachedReadTokens = g.Sum(u => (long)u.CachedReadTokens),
                CallCount = g.Count(),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Ordered in memory rather than in SQL: the row count is bounded by distinct model names, and
        // it keeps the aggregation translation simple.
        List<AiUsageByModelDto> byModel = rows
            .OrderBy(r => r.Model, StringComparer.Ordinal)
            .Select(r => new AiUsageByModelDto(
                r.Model, r.InputTokens, r.OutputTokens, r.CachedReadTokens, r.CallCount))
            .ToList();

        return new AiUsageDto(
            from,
            to,
            byModel.Sum(m => m.InputTokens),
            byModel.Sum(m => m.OutputTokens),
            byModel.Sum(m => m.CachedReadTokens),
            byModel);
    }
}
