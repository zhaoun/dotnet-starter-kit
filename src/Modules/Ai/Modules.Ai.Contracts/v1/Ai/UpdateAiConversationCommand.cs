using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Renames and/or changes the status of a conversation. Both fields are optional and a null field is
/// left alone, so one endpoint covers rename, archive and unarchive instead of three.
/// </summary>
public sealed record UpdateAiConversationCommand(
    Guid ConversationId,
    string? Title = null,
    AiConversationStatus? Status = null) : ICommand<AiConversationDto>;
