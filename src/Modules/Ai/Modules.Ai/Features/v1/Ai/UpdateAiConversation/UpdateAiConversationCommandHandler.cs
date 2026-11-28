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
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;

public sealed class UpdateAiConversationCommandHandler(
    AiDbContext dbContext,
    IOptions<AiOptions> options,
    ICurrentUser currentUser,
    IUserService userService)
    : ICommandHandler<UpdateAiConversationCommand, AiConversationDto>
{
    public async ValueTask<AiConversationDto> Handle(UpdateAiConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        Guid userId = currentUser.GetUserId();
        var conversation = await dbContext.AiConversations
            .FirstOrDefaultAsync(c => c.Id == command.ConversationId && c.CreatedByUserId == userId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException($"AI conversation {command.ConversationId} not found.")
                .Localized<AiResources>("Ai.ConversationNotFound", command.ConversationId);

        if (command.Title is not null)
        {
            conversation.Rename(command.Title);
        }

        if (command.Status is { } status)
        {
            conversation.SetStatus(status);
        }

        if (command.ApprovalMode is { } approvalMode)
        {
            if (approvalMode == AiApprovalMode.AutoApprove
                && !await userService.HasPermissionAsync(userId.ToString(), AiPermissions.Ai.Approve, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new ForbiddenException("Changing a conversation to automatic approval requires the AI approval permission.")
                    .Localized<AiResources>("Ai.ApprovalModeForbidden");
            }

            conversation.SetApprovalMode(approvalMode);
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        int messageCount = await dbContext.AiMessages
            .CountAsync(m => m.ConversationId == conversation.Id, cancellationToken)
            .ConfigureAwait(false);

        bool configured = options.Value.Sandbox.IsConfigured;
        AiLeaseStatus leaseStatus = await dbContext.AiSandboxLeases.AsNoTracking()
            .Where(l => l.ConversationId == conversation.Id)
            .Select(l => l.Status)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return conversation.ToDto(messageCount, configured, AiMappings.SandboxStatus(configured, leaseStatus));
    }
}
