using FSH.Modules.Ai.Contracts.Dtos;

namespace FSH.Modules.Ai.Domain;

internal static class AiMappings
{
    /// <summary>
    /// Projects the aggregate onto its read-side DTO. The session-resumption fields are deliberately
    /// not carried across: provider-side continuation state is never an authorization boundary and
    /// must not reach a client.
    /// </summary>
    public static AiConversationDto ToDto(
        this AiConversation conversation,
        int messageCount,
        bool fileToolsEnabled,
        AiSandboxRuntimeStatus sandboxStatus) => new(
        conversation.Id,
        conversation.Title,
        conversation.Status,
        conversation.CreatedByUserId,
        conversation.CreatedAtUtc,
        conversation.UpdatedAtUtc,
        messageCount,
        conversation.ModelId,
        conversation.ApprovalMode,
        fileToolsEnabled,
        sandboxStatus);

    /// <summary>Projects one transcript row onto its read-side DTO.</summary>
    public static AiMessageDto ToDto(this AiMessage message) => new(
        message.Id,
        message.ConversationId,
        message.Role,
        message.Content,
        message.InputTokens,
        message.OutputTokens,
        message.CreatedAtUtc,
        message.ToolName,
        message.ToolCallId,
        message.Payload);

    /// <summary>
    /// What the reader should expect from file work: no sandbox at all, one ready to go, one parked
    /// that has to be woken, or one that will be built on demand. <paramref name="leaseStatus"/> is
    /// <see cref="AiLeaseStatus.Pending"/> when the conversation has no lease at all.
    /// </summary>
    public static AiSandboxRuntimeStatus SandboxStatus(bool configured, AiLeaseStatus leaseStatus) =>
        (configured, leaseStatus) switch
        {
            (false, _) => AiSandboxRuntimeStatus.Off,
            (_, AiLeaseStatus.Active) => AiSandboxRuntimeStatus.Ready,
            (_, AiLeaseStatus.Suspended) => AiSandboxRuntimeStatus.Suspended,
            _ => AiSandboxRuntimeStatus.Cold,
        };
}
