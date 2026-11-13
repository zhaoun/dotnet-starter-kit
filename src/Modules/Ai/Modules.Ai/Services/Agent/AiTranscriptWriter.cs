using System.Text.Json;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// The single writer of transcript rows. Both the history provider and the usage-accounting agent
/// call it, so a turn that aborts still lands its question and its partial answer.
///
/// Idempotency lives in the session's state bag, not in an instance field: one provider instance is
/// reused across sessions.
/// </summary>
internal sealed class AiTranscriptWriter(AiDbContext dbContext, ILogger<AiTranscriptWriter> logger)
{
    public const string WatermarkKey = "fsh.ai.transcript.written";

    private const int MaxContentLength = 32768;
    private const int MaxPayloadLength = 65536;

    // The function-invoking client prefixes the tool-call id to form the AG-UI interrupt id. Pinned by
    // AguiHostingProbeTests so a change in that convention fails a test instead of silently breaking
    // resume-after-reload.
    private const string InterruptIdPrefix = "ficc_";

    /// <summary>
    /// Starts a new run's dedupe scope. Without this the fingerprint set would accumulate across the
    /// whole conversation and silently swallow a later turn that repeats an earlier message's text.
    /// </summary>
    public static void BeginRun(AgentSession? session) => session?.StateBag.TryRemoveValue(WatermarkKey);

    public async Task WriteAsync(
        Guid conversationId,
        AgentSession? session,
        IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken = default)
    {
        if (messages.Count == 0)
        {
            return;
        }

        AiConversation? conversation = await dbContext.AiConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken)
            .ConfigureAwait(false);

        if (conversation is null)
        {
            return;
        }

        HashSet<string> written = ReadFingerprints(session);
        ToolRows persisted = await LoadToolRowsAsync(conversationId, cancellationToken).ConfigureAwait(false);
        bool changed = false;

        foreach (ChatMessage message in messages)
        {
            changed |= Append(conversation, message, written, persisted);
        }

        if (!changed)
        {
            return;
        }

        WriteFingerprints(session, written);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Tool identities already in the transcript, keyed by call id and payload kind. Unlike text, a
    /// tool call has a stable identity, so it must dedupe across runs too: a resumed run replays the
    /// restored approval request, and a per-run scope would store a second copy of it.
    /// </summary>
    private async Task<ToolRows> LoadToolRowsAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.AiMessages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.ToolCallId != null)
            .Select(m => new { m.ToolCallId, m.ToolName, m.Payload })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        ToolRows result = new();
        foreach (var row in rows)
        {
            string kind = PayloadKind(row.Payload);
            result.Identities.Add($"{row.ToolCallId}|{kind}");
            if (kind == "toolCall" && row.ToolName is not null)
            {
                result.Names[row.ToolCallId!] = row.ToolName;
            }
        }

        return result;
    }

    private static string PayloadKind(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("kind", out JsonElement kind)
                ? kind.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            // A truncated payload is still a transcript row; treat it as an unknown kind rather than
            // failing the whole write.
            return string.Empty;
        }
    }

    private sealed class ToolRows
    {
        public HashSet<string> Identities { get; } = [];

        public Dictionary<string, string> Names { get; } = [];
    }

    private bool Append(AiConversation conversation, ChatMessage message, HashSet<string> written, ToolRows persisted)
    {
        bool changed = false;

        // A thinking-mode provider requires the reasoning behind a tool call to be sent back with it.
        // It lives on the same assistant message, so it is captured here and stored on the call row.
        string reasoning = string.Concat(message.Contents.OfType<TextReasoningContent>().Select(c => c.Text));

        foreach (AIContent content in message.Contents)
        {
            switch (content)
            {
                case TextContent text when !string.IsNullOrWhiteSpace(text.Text):
                    AiMessageRole role = message.Role == ChatRole.Assistant ? AiMessageRole.Assistant : AiMessageRole.User;
                    string body = Truncate(text.Text, MaxContentLength);
                    if (written.Add($"text:{role}:{body}"))
                    {
                        conversation.AddMessage(role, body);
                        changed = true;
                    }

                    break;

                case ToolApprovalRequestContent approval:
                    if (FirstToolWrite(written, persisted, approval.ToolCall.CallId, "approvalRequest"))
                    {
                        conversation.AddToolMessage(
                            AiMessageRole.ApprovalRequest,
                            Truncate($"Approval required for tool call: {ToolName(approval.ToolCall)}", MaxContentLength),
                            ToolName(approval.ToolCall),
                            approval.ToolCall.CallId,
                            Payload(new
                            {
                                kind = "approvalRequest",
                                interruptId = InterruptIdPrefix + approval.ToolCall.CallId,
                                toolCallId = approval.ToolCall.CallId,
                                arguments = Arguments(approval.ToolCall),
                            }));
                        changed = true;
                    }

                    break;

                case ToolApprovalResponseContent decision:
                    if (FirstToolWrite(written, persisted, decision.ToolCall.CallId, "approvalResponse"))
                    {
                        conversation.AddToolMessage(
                            AiMessageRole.Tool,
                            Truncate($"Approval {(decision.Approved ? "granted" : "denied")}: {ToolName(decision.ToolCall)}", MaxContentLength),
                            ToolName(decision.ToolCall),
                            decision.ToolCall.CallId,
                            Payload(new { kind = "approvalResponse", approved = decision.Approved, reason = decision.Reason }));
                        changed = true;
                    }

                    break;

                case FunctionCallContent call:
                    if (FirstToolWrite(written, persisted, call.CallId, "toolCall"))
                    {
                        persisted.Names[call.CallId] = call.Name;
                        conversation.AddToolMessage(
                            AiMessageRole.Tool,
                            Truncate($"{call.Name}({Arguments(call)})", MaxContentLength),
                            call.Name,
                            call.CallId,
                            Payload(new { kind = "toolCall", arguments = call.Arguments, reasoning }));
                        changed = true;
                    }

                    break;

                case FunctionResultContent result:
                    if (FirstToolWrite(written, persisted, result.CallId, "toolResult"))
                    {
                        // FunctionResultContent carries no name; the call row does. Without this the
                        // result card in the UI is labelled "tool" instead of the tool that ran.
                        string toolName = persisted.Names.TryGetValue(result.CallId, out string? known)
                            ? known
                            : "tool";
                        conversation.AddToolMessage(
                            AiMessageRole.Tool,
                            Truncate(result.Result?.ToString() ?? "(no result)", MaxContentLength),
                            toolName,
                            result.CallId,
                            Payload(new { kind = "toolResult", result = result.Result?.ToString() }));
                        changed = true;
                    }

                    break;

                default:
                    break;
            }
        }

        return changed;
    }

    private static bool FirstToolWrite(HashSet<string> written, ToolRows persisted, string callId, string kind) =>
        !persisted.Identities.Contains($"{callId}|{kind}")
        && written.Add($"{kind}:{callId}")
        && persisted.Identities.Add($"{callId}|{kind}");

    private static string ToolName(ToolCallContent call) =>
        call is FunctionCallContent function ? function.Name : "tool";

    private static string? Arguments(ToolCallContent call) =>
        call is FunctionCallContent function && function.Arguments is not null
            ? JsonSerializer.Serialize(function.Arguments)
            : null;

    private string Payload(object value) =>
        Truncate(JsonSerializer.Serialize(value), MaxPayloadLength);

    private string Truncate(string value, int max)
    {
        if (value.Length <= max)
        {
            return value;
        }

        // Silent truncation of a payload can break a later resume, so it must be visible in logs.
        logger.LogWarning(
            "Truncated an agent transcript value from {OriginalLength} to {MaxLength} characters",
            value.Length, max);

        return value[..max];
    }

    private static HashSet<string> ReadFingerprints(AgentSession? session) =>
        session is not null && session.StateBag.TryGetValue<HashSet<string>>(WatermarkKey, out HashSet<string>? written) && written is not null
            ? written
            : [];

    private static void WriteFingerprints(AgentSession? session, HashSet<string> written) =>
        session?.StateBag.SetValue(WatermarkKey, written);
}