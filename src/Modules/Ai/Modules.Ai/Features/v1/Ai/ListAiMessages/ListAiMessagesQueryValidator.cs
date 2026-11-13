using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;

namespace FSH.Modules.Ai.Features.v1.Ai.ListAiMessages;

public sealed class ListAiMessagesQueryValidator : AbstractValidator<ListAiMessagesQuery>
{
    /// <summary>Upper bound the handler also clamps to; shared so the two cannot drift.</summary>
    internal const int MaxPageSize = 200;

    public ListAiMessagesQueryValidator()
    {
        RuleFor(x => x.ConversationId).NotEmpty();
        RuleFor(x => x.PageNumber).GreaterThan(0);
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize);
    }
}
