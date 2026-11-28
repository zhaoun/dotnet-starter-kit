using FSH.Framework.Core.Context;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.ListAiConversations;

public sealed class ListAiConversationsQueryHandler(AiDbContext dbContext, IOptions<AiOptions> options, ICurrentUser currentUser)
    : IQueryHandler<ListAiConversationsQuery, PagedResponse<AiConversationDto>>
{
    public async ValueTask<PagedResponse<AiConversationDto>> Handle(
        ListAiConversationsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        int page = query.PageNumber < 1 ? 1 : query.PageNumber;
        int size = query.PageSize is < 1 or > ListAiConversationsQueryValidator.MaxPageSize
            ? 20
            : query.PageSize;

        Guid userId = currentUser.GetUserId();
        IQueryable<AiConversation> q = dbContext.AiConversations
            .AsNoTracking()
            .Where(c => c.CreatedByUserId == userId);

        if (query.Status is { } status)
        {
            q = q.Where(c => c.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            string term = query.Search.Trim();
            q = q.Where(c => EF.Functions.ILike(c.Title, $"%{term}%"));
        }

        q = ApplySort(q, query.SortBy, query.SortDir);

        long total = await q.LongCountAsync(cancellationToken).ConfigureAwait(false);

        // Projected to scalars, never to the entity: a page of AiConversation rows would drag a page of
        // serialized SessionState blobs out of the database for a list that shows only titles.
        var rows = await q
            .Skip(PaginationExtensions.GetOffset(page, size))
            .Take(size)
            .Select(c => new
            {
                c.Id,
                c.Title,
                c.Status,
                c.CreatedByUserId,
                c.CreatedAtUtc,
                c.UpdatedAtUtc,
                c.ModelId,
                c.ApprovalMode,
                MessageCount = dbContext.AiMessages.Count(m => m.ConversationId == c.Id),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // One lookup for the whole page rather than one per row: the list shows many conversations and
        // the reader only needs to know where each environment stands.
        bool sandboxOn = options.Value.Sandbox.IsConfigured;
        Dictionary<Guid, AiLeaseStatus> leases = sandboxOn
            ? (await dbContext.AiSandboxLeases.AsNoTracking()
                .Where(l => l.ConversationId != Guid.Empty)
                .Select(l => new { l.ConversationId, l.Status })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
                .ToDictionary(l => l.ConversationId, l => l.Status)
            : [];

        return new PagedResponse<AiConversationDto>
        {
            Items = rows
                .Select(r => new AiConversationDto(
                    r.Id, r.Title, r.Status, r.CreatedByUserId, r.CreatedAtUtc, r.UpdatedAtUtc, r.MessageCount, r.ModelId,
                    r.ApprovalMode,
                    sandboxOn,
                    AiMappings.SandboxStatus(sandboxOn, leases.GetValueOrDefault(r.Id))))
                .ToList(),
            PageNumber = page,
            PageSize = size,
            TotalCount = total,
            TotalPages = (int)Math.Ceiling(total / (double)size),
        };
    }

    private static IQueryable<AiConversation> ApplySort(IQueryable<AiConversation> q, string? sortBy, string? sortDir)
    {
        bool desc = !string.Equals(sortDir, "asc", StringComparison.OrdinalIgnoreCase);
        return (sortBy?.ToUpperInvariant()) switch
        {
            "TITLE"  => desc ? q.OrderByDescending(c => c.Title)  : q.OrderBy(c => c.Title),
            "STATUS" => desc ? q.OrderByDescending(c => c.Status) : q.OrderBy(c => c.Status),
            _        => desc ? q.OrderByDescending(c => c.CreatedAtUtc) : q.OrderBy(c => c.CreatedAtUtc),
        };
    }
}
