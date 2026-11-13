namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// One transcript row. <see cref="Role"/> is a string on the wire (the enum carries a
/// <c>JsonStringEnumConverter</c>). Tool and approval rows carry <see cref="Payload"/> — the
/// authoritative JSON, including the interrupt id a client needs to resume after a reload —
/// while <see cref="Content"/> stays a readable summary.
/// </summary>
public sealed record AiMessageDto(
    Guid Id,
    Guid ConversationId,
    AiMessageRole Role,
    string Content,
    int InputTokens,
    int OutputTokens,
    DateTime CreatedAtUtc,
    string? ToolName = null,
    string? ToolCallId = null,
    string? Payload = null);
