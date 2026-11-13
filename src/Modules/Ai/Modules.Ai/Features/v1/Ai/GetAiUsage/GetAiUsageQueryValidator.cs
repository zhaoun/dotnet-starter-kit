using System.Globalization;
using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiUsage;

public sealed class GetAiUsageQueryValidator : AbstractValidator<GetAiUsageQuery>
{
    /// <summary>
    /// Widest window the ledger will aggregate. Unbounded means a caller can ask for a full-table
    /// grouping over every row the tenant has ever written.
    /// </summary>
    public const int MaxWindowDays = 366;

    public GetAiUsageQueryValidator()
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
                context.AddFailure(nameof(GetAiUsageQuery.ToUtc), "ToUtc must be later than FromUtc.");
                return;
            }

            if (window.TotalDays > MaxWindowDays)
            {
                context.AddFailure(
                    nameof(GetAiUsageQuery.ToUtc),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The window must not exceed {MaxWindowDays} days."));
            }
        });
    }
}
