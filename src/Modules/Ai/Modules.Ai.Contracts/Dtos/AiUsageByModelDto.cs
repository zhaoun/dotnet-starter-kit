namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// One model's share of <see cref="AiUsageDto"/> for the requested window.
/// </summary>
public sealed record AiUsageByModelDto(
    string Model,
    long InputTokens,
    long OutputTokens,
    long CachedReadTokens,
    int CallCount);
