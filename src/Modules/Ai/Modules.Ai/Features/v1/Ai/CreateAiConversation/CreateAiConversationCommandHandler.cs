using System.Net;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;

public sealed class CreateAiConversationCommandHandler(
    AiDbContext dbContext,
    ICurrentUser currentUser)
    : ICommandHandler<CreateAiConversationCommand, Guid>
{
    public async ValueTask<Guid> Handle(CreateAiConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        Guid createdByUserId = currentUser.GetUserId();
        if (createdByUserId == Guid.Empty)
        {
            throw new CustomException(
                "Cannot create an AI conversation without an authenticated user.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Unauthorized)
                .Localized<AiResources>("Ai.CreatorRequired");
        }

        var conversation = AiConversation.Create(command.Title, createdByUserId, command.ModelId);

        dbContext.AiConversations.Add(conversation);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return conversation.Id;
    }
}
