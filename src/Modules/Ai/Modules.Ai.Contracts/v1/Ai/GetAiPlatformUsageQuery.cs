using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Platform-wide AI token consumption across all tenants, for operator monitoring (<c>Ai.MonitorPlatform</c>).
/// A null bound defaults to the last 30 days; the validator caps the window so a caller cannot ask for
/// an unbounded scan of the ledger.
/// </summary>
public sealed record GetAiPlatformUsageQuery(DateTime? FromUtc = null, DateTime? ToUtc = null)
    : IQuery<AiPlatformUsageDto>;