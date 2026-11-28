using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Localization;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Features.v1.Ai.DeleteAiConversation;

public sealed class DeleteAiConversationCommandHandler(AiDbContext dbContext, ICurrentUser currentUser)
    : ICommandHandler<DeleteAiConversationCommand>
{
    public async ValueTask<Unit> Handle(DeleteAiConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Tracked on purpose: Remove is what the AuditableEntitySaveChangesInterceptor turns into a
        // soft delete, and it needs the entity in the change tracker to do it.
        Guid userId = currentUser.GetUserId();
        var conversation = await dbContext.AiConversations
            .FirstOrDefaultAsync(c => c.Id == command.ConversationId && c.CreatedByUserId == userId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException($"AI conversation {command.ConversationId} not found.")
                .Localized<AiResources>("Ai.ConversationNotFound", command.ConversationId);

        dbContext.AiConversations.Remove(conversation);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Unit.Value;
    }
}
