using System.Text.Json;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// Replays the transcript from EF and writes new rows back through the single transcript writer.
///
/// Tool calls and results are replayed as real <see cref="FunctionCallContent"/> /
/// <see cref="FunctionResultContent"/>, not just their readable summaries. With a custom provider the
/// session carries no messages of its own, so this replay IS the model's context: dropping the
/// assistant message that requested a tool leaves an orphaned tool result, which OpenAI-compatible
/// providers reject. Approval rows are skipped — the framework restores that state from the session.
///
/// Nothing session-specific lives in an instance field: one provider instance serves many sessions.
/// </summary>
internal sealed class AiChatHistoryProvider(
    AiDbContext dbContext,
    IOptions<AiOptions> options,
    AiAgentSessionContext sessionContext,
    AiTranscriptWriter writer) : ChatHistoryProvider
{
    public override IReadOnlyList<string> StateKeys => [AiTranscriptWriter.WatermarkKey];

    protected override async ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(
        InvokingContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (sessionContext.ConversationId == Guid.Empty)
        {
            return [];
        }

        int limit = options.Value.HistoryMessageLimit;

        // Newest-first then reversed: Take on an ascending query would keep the OLDEST rows and
        // silently drop the recent context. Id is a v7 GUID, so it breaks CreatedAtUtc ties.
        List<AiMessage> recent = await dbContext.AiMessages
            .AsNoTracking()
            .Where(m => m.ConversationId == sessionContext.ConversationId)
            .OrderByDescending(m => m.CreatedAtUtc)
            .ThenByDescending(m => m.Id)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // The caller already carries these messages, so replaying them would send them twice. This
        // must be scoped to the request, not to "everything written this run": a run makes several
        // model calls, and a tool call produced by an earlier iteration is persisted by then but is
        // still needed in the next request.
        HashSet<string> inRequest = RequestIdentities(context.RequestMessages);

        var history = new List<ChatMessage>(recent.Count);
        List<AIContent>? pendingCalls = null;

        for (int i = recent.Count - 1; i >= 0; i--)
        {
            AiMessage row = recent[i];

            if (row.ToolCallId is null)
            {
                FlushCalls(history, ref pendingCalls);
                AiMessageRole role = row.Role == AiMessageRole.Assistant ? AiMessageRole.Assistant : AiMessageRole.User;
                if (inRequest.Contains($"text:{role}:{row.Content}"))
                {
                    continue;
                }

                history.Add(Tagged(new ChatMessage(
                    role == AiMessageRole.Assistant ? ChatRole.Assistant : ChatRole.User,
                    row.Content)));
                continue;
            }

            string kind = PayloadKind(row.Payload);
            if (inRequest.Contains($"{kind}:{row.ToolCallId}"))
            {
                continue;
            }

            switch (kind)
            {
                // A tool result must be preceded by the assistant message that requested it, or the
                // provider rejects the request as an orphaned tool message. Approval rows are not
                // wire messages: the framework restores that state from the session itself.
                case "toolCall":
                    if (pendingCalls is null)
                    {
                        pendingCalls = [];

                        // Thinking-mode providers reject a replayed tool call whose reasoning is
                        // missing, so it travels with the call row and is restored first.
                        string? reasoning = Read(row.Payload, "reasoning")?.GetString();
                        if (!string.IsNullOrEmpty(reasoning))
                        {
                            pendingCalls.Add(new TextReasoningContent(reasoning));
                        }
                    }

                    pendingCalls.Add(new FunctionCallContent(
                        row.ToolCallId,
                        row.ToolName ?? "tool",
                        Arguments(row.Payload)));
                    break;

                case "toolResult":
                    FlushCalls(history, ref pendingCalls);
                    history.Add(Tagged(new ChatMessage(
                        ChatRole.Tool,
                        [new FunctionResultContent(row.ToolCallId, Result(row.Payload))])));
                    break;

                default:
                    break;
            }
        }

        FlushCalls(history, ref pendingCalls);
        return history;
    }

    private static HashSet<string> RequestIdentities(IEnumerable<ChatMessage> messages)
    {
        HashSet<string> identities = [];
        foreach (ChatMessage message in messages)
        {
            foreach (AIContent content in message.Contents)
            {
                switch (content)
                {
                    case TextContent text when !string.IsNullOrWhiteSpace(text.Text):
                        AiMessageRole role = message.Role == ChatRole.Assistant
                            ? AiMessageRole.Assistant
                            : AiMessageRole.User;
                        identities.Add($"text:{role}:{text.Text.Trim()}");
                        break;

                    case FunctionCallContent call:
                        identities.Add($"toolCall:{call.CallId}");
                        break;

                    case FunctionResultContent result:
                        identities.Add($"toolResult:{result.CallId}");
                        break;

                    default:
                        break;
                }
            }
        }

        return identities;
    }

    private static void FlushCalls(List<ChatMessage> history, ref List<AIContent>? calls)
    {
        if (calls is null || calls.Count == 0)
        {
            return;
        }

        history.Add(Tagged(new ChatMessage(ChatRole.Assistant, calls)));
        calls = null;
    }

    private static ChatMessage Tagged(ChatMessage message)
    {
        // Tag the source so the base class's request filter excludes these on the way back in;
        // otherwise every replayed row would be stored again on each turn.
        message.AdditionalProperties ??= [];
        message.AdditionalProperties[AgentRequestMessageSourceAttribution.AdditionalPropertiesKey] =
            new AgentRequestMessageSourceAttribution(
                AgentRequestMessageSourceType.ChatHistory,
                nameof(AiChatHistoryProvider));
        return message;
    }

    private static string PayloadKind(string? payload) => Read(payload, "kind")?.GetString() ?? string.Empty;

    private static IDictionary<string, object?>? Arguments(string? payload)
    {
        JsonElement? element = Read(payload, "arguments");
        return element is { ValueKind: JsonValueKind.Object } value
            ? JsonSerializer.Deserialize<Dictionary<string, object?>>(value.GetRawText())
            : null;
    }

    private static string? Result(string? payload)
    {
        JsonElement? element = Read(payload, "result");
        return element is null ? null : element.Value.GetString();
    }

    private static JsonElement? Read(string? payload, string property)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty(property, out JsonElement value)
                ? value.Clone()
                : null;
        }
        catch (JsonException)
        {
            // A truncated payload must not break the replay of every other row.
            return null;
        }
    }

    protected override async ValueTask StoreChatHistoryAsync(
        InvokedContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (sessionContext.ConversationId == Guid.Empty)
        {
            return;
        }

        List<ChatMessage> messages = [.. context.RequestMessages];
        if (context.ResponseMessages is not null)
        {
            messages.AddRange(context.ResponseMessages);
        }

        await writer.WriteAsync(sessionContext.ConversationId, context.Session, messages, cancellationToken)
            .ConfigureAwait(false);
    }
}