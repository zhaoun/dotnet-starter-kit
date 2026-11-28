using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;

public sealed class UpdateAiConversationCommandValidator : AbstractValidator<UpdateAiConversationCommand>
{
    public UpdateAiConversationCommandValidator()
    {
        RuleFor(x => x.ConversationId).NotEmpty();

        // A null title means "leave it alone"; a supplied one must be usable, because Rename rejects
        // blank input and would otherwise surface as a 500.
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200).When(x => x.Title is not null);
        RuleFor(x => x.Status).IsInEnum().When(x => x.Status.HasValue);
        RuleFor(x => x.ApprovalMode).IsInEnum().When(x => x.ApprovalMode.HasValue);
    }
}
