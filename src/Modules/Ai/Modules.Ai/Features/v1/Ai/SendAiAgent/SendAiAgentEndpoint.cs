using System.Net;
using System.Text.Json;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services.Agent;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace FSH.Modules.Ai.Features.v1.Ai.SendAiAgent;

/// <summary>
/// The agent run endpoint, speaking AG-UI. One route carries both a new message and an approval
/// answer: the protocol returns approvals in <c>RunAgentInput.resume</c> on a continuation run, so
/// there is no separate approval endpoint.
///
/// The host's agent selector is synchronous while the preflight and the agent factory are not, so the
/// async work runs in an endpoint filter and the selector only reads what it produced. Blocking on
/// the async work inside the selector would be sync-over-async on a request thread.
/// </summary>
public static class SendAiAgentEndpoint
{
    private const string AgentItemKey = "fsh.ai.agent";

    /// <summary>Matches the AiMessages.Content column width, as the deleted request validator did.</summary>
    private const int MaxContentLength = 32768;

    /// <summary>Bounds the whole envelope, which also carries resume payloads and tool arguments.</summary>
    private const int MaxBodyLength = 1024 * 1024;

    internal static IEndpointConventionBuilder MapSendAiAgentEndpoint(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints
            .MapAGUIServer("/agent", context =>
                context.Items[AgentItemKey] as AIAgent
                    ?? throw new InvalidOperationException("The agent preflight did not run for this request."))
            .AddEndpointFilter(RunPreflightAsync)
            .RequirePermission(AiPermissions.Ai.Send)
            .RequireRateLimiting(AiModule.SendRateLimitPolicy)
            .WithName("SendAiAgent")
            .WithSummary("Runs the AI agent over AG-UI, streaming events and surfacing tool approvals.");
    }

    private static async ValueTask<object?> RunPreflightAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;
        CancellationToken cancellationToken = http.RequestAborted;

        (Guid conversationId, bool isApprovalResume, string? modelId) = await ReadInputAsync(http.Request, cancellationToken)
            .ConfigureAwait(false);

        AiAgentRunPreflight preflight = http.RequestServices.GetRequiredService<AiAgentRunPreflight>();
        Domain.AiConversation conversation = await preflight
            .RunAsync(conversationId, isApprovalResume, cancellationToken)
            .ConfigureAwait(false);

        IAiAgentFactory factory = http.RequestServices.GetRequiredService<IAiAgentFactory>();
        http.Items[AgentItemKey] = await factory
            .CreateAsync(conversation, modelId, cancellationToken)
            .ConfigureAwait(false);

        return await next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the thread id and whether this run answers an interrupt. The body is buffered and rewound
    /// so the host still deserializes it afterwards.
    /// </summary>
    private static async Task<(Guid ConversationId, bool IsApprovalResume, string? ModelId)> ReadInputAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        request.EnableBuffering();

        // The host's filter has already drained the body; AiModule.ConfigureMiddleware buffered it
        // ahead of the pipeline, so rewinding is what makes it readable here.
        if (request.Body.CanSeek)
        {
            request.Body.Position = 0;
        }

        string body;
        using (var reader = new StreamReader(request.Body, leaveOpen: true))
        {
            body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        request.Body.Position = 0;

        if (string.IsNullOrWhiteSpace(body))
        {
            return (Guid.Empty, false, null);
        }

        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;

        GuardSize(body, root);

        Guid conversationId = root.TryGetProperty("threadId", out JsonElement thread)
            && Guid.TryParse(thread.GetString(), out Guid parsed)
                ? parsed
                : Guid.Empty;

        bool isResume = root.TryGetProperty("resume", out JsonElement resume)
            && resume.ValueKind == JsonValueKind.Array
            && resume.GetArrayLength() > 0;

        string? modelId = root.TryGetProperty("modelId", out JsonElement model)
            && model.ValueKind == JsonValueKind.String
                ? model.GetString()
                : null;

        return (conversationId, isResume, modelId);
    }

    /// <summary>
    /// Replaces the bound the deleted SendAiMessageRequestValidator used to enforce. Without it an
    /// oversized prompt reaches the provider and is billed, and the whole body is held in memory.
    /// The per-message cap matches the AiMessages.Content column width.
    /// </summary>
    internal static void GuardSize(string body, JsonElement root)
    {
        if (body.Length > MaxBodyLength)
        {
            throw new CustomException(
                "The agent request is too large.",
                (IEnumerable<string>?)null,
                HttpStatusCode.BadRequest)
                .Localized<AiResources>("Ai.RequestTooLarge", MaxBodyLength);
        }

        if (!root.TryGetProperty("messages", out JsonElement messages) || messages.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement message in messages.EnumerateArray())
        {
            if (message.TryGetProperty("content", out JsonElement content)
                && content.ValueKind == JsonValueKind.String
                && (content.GetString()?.Length ?? 0) > MaxContentLength)
            {
                throw new CustomException(
                    "The message is too long.",
                    (IEnumerable<string>?)null,
                    HttpStatusCode.BadRequest)
                    .Localized<AiResources>("Ai.MessageTooLong", MaxContentLength);
            }
        }
    }
}