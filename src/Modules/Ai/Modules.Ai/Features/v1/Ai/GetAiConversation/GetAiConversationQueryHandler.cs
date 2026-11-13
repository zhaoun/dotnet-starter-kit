using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiConversation;

public sealed class GetAiConversationQueryHandler(
    AiDbContext dbContext,
    ICurrentUser currentUser,
    IOptions<AiOptions> options)
    : IQueryHandler<GetAiConversationQuery, AiConversationDto>
{
    public async ValueTask<AiConversationDto> Handle(GetAiConversationQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        Guid userId = currentUser.GetUserId();

        // Materializes the row, SessionState included. That is acceptable for a single conversation and
        // is what the resume path needs anyway; the list endpoint projects instead so a page of rows
        // never drags a page of serialized sessions out of the database.
        // Ownership is part of the lookup: a foreign id reads as 404, never as someone else's transcript.
        var conversation = await dbContext.AiConversations
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == query.ConversationId && c.CreatedByUserId == userId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException($"AI conversation {query.ConversationId} not found.")
                .Localized<AiResources>("Ai.ConversationNotFound", query.ConversationId);

        int messageCount = await dbContext.AiMessages
            .CountAsync(m => m.ConversationId == conversation.Id, cancellationToken)
            .ConfigureAwait(false);

        // The reader needs to know whether a file operation is instant or costs a few seconds to
        // wake or build the environment. That is the promise; which vendor is behind it is not.
        bool configured = options.Value.Sandbox.IsConfigured;
        AiLeaseStatus leaseStatus = await dbContext.AiSandboxLeases.AsNoTracking()
            .Where(l => l.ConversationId == conversation.Id)
            .Select(l => l.Status)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return conversation.ToDto(messageCount, configured, AiMappings.SandboxStatus(configured, leaseStatus));
    }
}
