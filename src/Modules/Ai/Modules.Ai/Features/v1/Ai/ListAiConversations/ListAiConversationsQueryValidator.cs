using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;

namespace FSH.Modules.Ai.Features.v1.Ai.ListAiConversations;

public sealed class ListAiConversationsQueryValidator : AbstractValidator<ListAiConversationsQuery>
{
    /// <summary>Upper bound the handler also clamps to; kept here so the two cannot drift.</summary>
    internal const int MaxPageSize = 200;

    public ListAiConversationsQueryValidator()
    {
        RuleFor(x => x.PageNumber).GreaterThan(0);
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize);
        RuleFor(x => x.Search).MaximumLength(200);
    }
}
