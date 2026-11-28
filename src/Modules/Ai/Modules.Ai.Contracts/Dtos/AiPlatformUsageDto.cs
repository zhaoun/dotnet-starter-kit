namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// Platform-wide AI token consumption over a window, aggregated across every tenant for an operator
/// holding <c>Ai.MonitorPlatform</c>. This is the module's own token ledger, not a vendor's billed amount.
/// Broken down per model and per UTC day.
/// </summary>
public sealed record AiPlatformUsageDto(
    DateTime FromUtc,
    DateTime ToUtc,
    long TotalInputTokens,
    long TotalOutputTokens,
    long TotalCachedReadTokens,
    IReadOnlyCollection<AiUsageByModelDto> ByModel,
    IReadOnlyCollection<AiUsageByDayDto> ByDay);