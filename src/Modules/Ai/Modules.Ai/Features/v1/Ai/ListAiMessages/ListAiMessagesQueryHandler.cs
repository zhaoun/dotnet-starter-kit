using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Features.v1.Ai.ListAiMessages;

public sealed class ListAiMessagesQueryHandler(AiDbContext dbContext, ICurrentUser currentUser)
    : IQueryHandler<ListAiMessagesQuery, PagedResponse<AiMessageDto>>
{
    public async ValueTask<PagedResponse<AiMessageDto>> Handle(ListAiMessagesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        Guid userId = currentUser.GetUserId();

        // Without this a deleted or foreign conversation id reads as "no messages yet" instead of 404,
        // and the chat UI cannot tell an empty transcript from a conversation that is gone. Ownership
        // is part of the lookup: tool payloads must not be readable by another user in the same tenant.
        bool exists = await dbContext.AiConversations
            .AnyAsync(c => c.Id == query.ConversationId && c.CreatedByUserId == userId, cancellationToken)
            .ConfigureAwait(false);
        if (!exists)
        {
            throw new NotFoundException($"AI conversation {query.ConversationId} not found.")
                .Localized<AiResources>("Ai.ConversationNotFound", query.ConversationId);
        }

        int page = query.PageNumber < 1 ? 1 : query.PageNumber;
        int size = query.PageSize is < 1 or > ListAiMessagesQueryValidator.MaxPageSize ? 50 : query.PageSize;

        // Oldest first: the order a transcript renders in. Id is a v7 GUID so it breaks timestamp ties
        // in creation order, which matters when a turn writes two rows in the same millisecond.
        IQueryable<AiMessage> q = dbContext.AiMessages
            .AsNoTracking()
            .Where(m => m.ConversationId == query.ConversationId)
            .OrderBy(m => m.CreatedAtUtc)
            .ThenBy(m => m.Id);

        long total = await q.LongCountAsync(cancellationToken).ConfigureAwait(false);

        List<AiMessage> rows = await q
            .Skip(PaginationExtensions.GetOffset(page, size))
            .Take(size)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new PagedResponse<AiMessageDto>
        {
            Items = rows.Select(m => m.ToDto()).ToList(),
            PageNumber = page,
            PageSize = size,
            TotalCount = total,
            TotalPages = (int)Math.Ceiling(total / (double)size),
        };
    }
}
