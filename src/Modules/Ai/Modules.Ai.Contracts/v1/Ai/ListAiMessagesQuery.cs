using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Transcript page for one conversation, oldest first — the order a chat UI renders in.
/// </summary>
public sealed record ListAiMessagesQuery : IQuery<PagedResponse<AiMessageDto>>
{
    public Guid ConversationId { get; init; }

    public int PageNumber { get; init; } = 1;

    public int PageSize { get; init; } = 50;
}
