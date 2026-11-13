using System.Globalization;
using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiPlatformUsage;

public sealed class GetAiPlatformUsageQueryValidator : AbstractValidator<GetAiPlatformUsageQuery>
{
    /// <summary>Widest window the platform ledger will aggregate, mirroring the tenant usage bound.</summary>
    public const int MaxWindowDays = 366;

    public GetAiPlatformUsageQueryValidator()
    {
        RuleFor(x => x).Custom((query, context) =>
        {
            if (!query.FromUtc.HasValue || !query.ToUtc.HasValue)
            {
                return;
            }

            TimeSpan window = query.ToUtc.Value - query.FromUtc.Value;
            if (window <= TimeSpan.Zero)
            {
                context.AddFailure(nameof(GetAiPlatformUsageQuery.ToUtc), "ToUtc must be later than FromUtc.");
                return;
            }

            if (window.TotalDays > MaxWindowDays)
            {
                context.AddFailure(
                    nameof(GetAiPlatformUsageQuery.ToUtc),
                    string.Create(CultureInfo.InvariantCulture, $"The window must not exceed {MaxWindowDays} days."));
            }
        });
    }
}