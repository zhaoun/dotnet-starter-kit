using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Localization;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Features.v1.Ai.DeleteAiConversation;

public sealed class DeleteAiConversationCommandHandler(AiDbContext dbContext)
    : ICommandHandler<DeleteAiConversationCommand>
{
    public async ValueTask<Unit> Handle(DeleteAiConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Tracked on purpose: Remove is what the AuditableEntitySaveChangesInterceptor turns into a
        // soft delete, and it needs the entity in the change tracker to do it.
        var conversation = await dbContext.AiConversations
            .FirstOrDefaultAsync(c => c.Id == command.ConversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException($"AI conversation {command.ConversationId} not found.")
                .Localized<AiResources>("Ai.ConversationNotFound", command.ConversationId);

        dbContext.AiConversations.Remove(conversation);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Unit.Value;
    }
}
