using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Fetches one conversation by id, scoped to the current tenant by the default query filter.
/// </summary>
public sealed record GetAiConversationQuery(Guid ConversationId) : IQuery<AiConversationDto>;
