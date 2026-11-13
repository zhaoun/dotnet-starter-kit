using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Paged conversation list for the current tenant. Declares <c>PageNumber</c>/<c>PageSize</c>, so
/// <c>HandlerValidatorPairingTests</c> requires a <c>ListAiConversationsQueryValidator</c> — the
/// handler clamps anyway, but the validator is what turns an out-of-range page into a 400.
///
/// Deliberately does not implement <c>IPagedQuery</c>: that interface wants nullable ints plus a
/// combined <c>Sort</c>, and the repo's other paginated queries (<c>SearchTicketsQuery</c>) use the
/// flat shape below.
/// </summary>
public sealed record ListAiConversationsQuery : IQuery<PagedResponse<AiConversationDto>>
{
    public string? Search { get; init; }

    public AiConversationStatus? Status { get; init; }

    public int PageNumber { get; init; } = 1;

    public int PageSize { get; init; } = 20;

    public string? SortBy { get; init; }

    public string? SortDir { get; init; }
}
