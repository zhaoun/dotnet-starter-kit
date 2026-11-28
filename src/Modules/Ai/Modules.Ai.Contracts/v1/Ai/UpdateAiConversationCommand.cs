using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Renames, changes the status, or changes tool approval behavior. All fields are optional and a null
/// field is left alone, so one endpoint covers the conversation settings without three commands.
/// </summary>
public sealed record UpdateAiConversationCommand(
    Guid ConversationId,
    string? Title = null,
    AiConversationStatus? Status = null,
    AiApprovalMode? ApprovalMode = null) : ICommand<AiConversationDto>;
