using System.Text.Json.Serialization;

namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// Lifecycle states an AI conversation transitions through.
///
/// Only <see cref="Active"/> is reachable in the first slice: conversations are created active and
/// soft-deleted. <see cref="Archived"/> exists so the second slice can park a conversation whose
/// agent session was suspended for an approval without deleting the transcript.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AiConversationStatus>))]
public enum AiConversationStatus
{
    Active = 0,
    Archived = 1,
}
