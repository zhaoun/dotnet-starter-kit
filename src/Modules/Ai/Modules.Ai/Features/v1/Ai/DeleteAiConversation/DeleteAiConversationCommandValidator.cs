using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;

namespace FSH.Modules.Ai.Features.v1.Ai.DeleteAiConversation;

public sealed class DeleteAiConversationCommandValidator : AbstractValidator<DeleteAiConversationCommand>
{
    public DeleteAiConversationCommandValidator()
    {
        RuleFor(x => x.ConversationId).NotEmpty();
    }
}
