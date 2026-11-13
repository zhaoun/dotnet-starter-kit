namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// Token consumption for the current tenant over a time window, broken down per model.
///
/// The ledger lives inside this module (<c>AiTokenUsage</c>) rather than in the shared quota resource
/// enum, which is protected and platform-wide: a tenant's AI spend is the module's own accounting.
/// </summary>
public sealed record AiUsageDto(
    DateTime FromUtc,
    DateTime ToUtc,
    long TotalInputTokens,
    long TotalOutputTokens,
    long TotalCachedReadTokens,
    IReadOnlyCollection<AiUsageByModelDto> ByModel);
