namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// One day's share of platform-wide AI token consumption (operator monitoring, across all tenants).
/// <see cref="Date"/> is the UTC calendar day the calls occurred on.
/// </summary>
public sealed record AiUsageByDayDto(
    DateTime Date,
    long InputTokens,
    long OutputTokens,
    long CachedReadTokens,
    int CallCount);