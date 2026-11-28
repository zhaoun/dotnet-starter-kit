using System.Net;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Identity.Contracts.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;

public sealed class CreateAiConversationCommandHandler(
    AiDbContext dbContext,
    ICurrentUser currentUser,
    IUserService userService)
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

        if (command.ApprovalMode == AiApprovalMode.AutoApprove
            && !await userService.HasPermissionAsync(createdByUserId.ToString(), AiPermissions.Ai.Approve, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new ForbiddenException("Creating an automatically approved conversation requires the AI approval permission.")
                .Localized<AiResources>("Ai.ApprovalModeForbidden");
        }

        var conversation = AiConversation.Create(command.Title, createdByUserId, command.ModelId, command.ApprovalMode);

        dbContext.AiConversations.Add(conversation);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return conversation.Id;
    }
}
