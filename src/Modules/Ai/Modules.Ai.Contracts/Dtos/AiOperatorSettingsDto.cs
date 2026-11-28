namespace FSH.Modules.Ai.Contracts.Dtos;

public sealed record AiOperatorSettingsDto(
    int MaxIterations,
    int ConfiguredDefault,
    bool IsDatabaseOverride,
    int MinimumIterations,
    int MaximumIterations,
    DateTime? UpdatedAtUtc);
