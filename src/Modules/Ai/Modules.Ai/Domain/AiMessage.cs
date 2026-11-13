using FSH.Framework.Core.Domain;
using FSH.Modules.Ai.Contracts.Dtos;

namespace FSH.Modules.Ai.Domain;

/// <summary>
/// One transcript row. Created via <see cref="AiConversation.AddMessage"/> so the parent aggregate stays
/// the consistency boundary — messages are never persisted independently.
///
/// Not soft-deletable: a message lives and dies with its conversation, which cascades.
/// </summary>
public sealed class AiMessage : BaseEntity<Guid>
{
    public Guid ConversationId { get; private set; }

    public AiMessageRole Role { get; private set; }

    public string Content { get; private set; } = default!;

    /// <summary>Tokens the provider billed for the prompt that produced this row, 0 when unknown.</summary>
    public int InputTokens { get; private set; }

    /// <summary>Tokens the provider billed for this row's own text, 0 when unknown.</summary>
    public int OutputTokens { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Tool that produced this row, null for plain user/assistant text.</summary>
    public string? ToolName { get; private set; }

    /// <summary>Provider tool-call id this row belongs to, null for plain text.</summary>
    public string? ToolCallId { get; private set; }

    /// <summary>
    /// Authoritative JSON payload for tool and approval rows (arguments, result, interrupt id).
    /// <see cref="Content"/> stays a human-readable projection so the transcript renders without
    /// parsing JSON.
    /// </summary>
    public string? Payload { get; private set; }

    private AiMessage() { }

    public static AiMessage Create(
        Guid conversationId,
        AiMessageRole role,
        string content,
        int inputTokens,
        int outputTokens)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);

        return new AiMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Role = role,
            Content = content.Trim(),
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CreatedAtUtc = DateTime.UtcNow,
        };
    }

    /// <summary>
    /// Appends a tool or approval row. <paramref name="content"/> is the readable summary;
    /// <paramref name="payload"/> is the JSON the resume path reads back.
    /// </summary>
    public static AiMessage CreateTool(
        Guid conversationId,
        AiMessageRole role,
        string content,
        string toolName,
        string toolCallId,
        string? payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolCallId);

        return new AiMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Role = role,
            Content = content.Trim(),
            ToolName = toolName.Trim(),
            ToolCallId = toolCallId.Trim(),
            Payload = payload,
            CreatedAtUtc = DateTime.UtcNow,
        };
    }
}
