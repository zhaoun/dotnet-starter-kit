using System.Text.Json.Serialization;

namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// Who produced a message in an AI conversation.
///
/// <see cref="Tool"/> and <see cref="ApprovalRequest"/> are declared now even though the first slice
/// never writes them: they are the transcript rows a later slice appends when the agent calls a tool
/// or parks the run to ask a human. Adding an enum member later is a data migration; adding it now is free.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AiMessageRole>))]
public enum AiMessageRole
{
    User = 0,
    Assistant = 1,
    Tool = 2,
    ApprovalRequest = 3,
}
