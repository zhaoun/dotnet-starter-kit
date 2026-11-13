using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;

public sealed class UpdateAiConversationCommandHandler(AiDbContext dbContext, IOptions<AiOptions> options)
    : ICommandHandler<UpdateAiConversationCommand, AiConversationDto>
{
    public async ValueTask<AiConversationDto> Handle(UpdateAiConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var conversation = await dbContext.AiConversations
            .FirstOrDefaultAsync(c => c.Id == command.ConversationId, cancellationToken)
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
