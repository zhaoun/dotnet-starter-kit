using System.ClientModel.Primitives;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Ai.Services;

internal sealed class AiReasoningPipelineTransport(
    HttpClient httpClient,
    ILogger? logger = null)
    : HttpClientPipelineTransport(httpClient)
{
    protected override void OnSendingRequest(PipelineMessage message, HttpRequestMessage httpRequest)
    {
        ArgumentNullException.ThrowIfNull(httpRequest);

        Dictionary<string, string>? reasoningByCall = AiReasoningContentScope.CurrentMap;
        if (reasoningByCall is null || httpRequest.Content is null)
        {
            return;
        }

        HttpContent originalContent = httpRequest.Content;
        JsonNode? root = JsonNode.Parse(originalContent.ReadAsStringAsync(message.CancellationToken).GetAwaiter().GetResult());
        if (root is not JsonObject payload || payload["messages"] is not JsonArray messages)
        {
            return;
        }

        int injected = 0;
        foreach (JsonNode? node in messages)
        {
            if (node is not JsonObject assistant
                || assistant["role"]?.GetValue<string>() != "assistant"
                || assistant["tool_calls"] is not JsonArray calls)
            {
                continue;
            }

            foreach (JsonNode? callNode in calls)
            {
                if (callNode is not JsonObject call
                    || call["id"]?.GetValue<string>() is not string callId
                    || !reasoningByCall.TryGetValue(callId, out string? reasoning))
                {
                    continue;
                }

                assistant["reasoning_content"] = reasoning;
                injected++;
            }
        }

        PropagateAcrossAssistantGroup(messages, ref injected);

        if (injected == 0)
        {
            return;
        }

        if (logger?.IsEnabled(LogLevel.Debug) == true)
        {
            logger.LogDebug("Injected reasoning content into {Count} assistant tool calls", injected);
        }
        httpRequest.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        originalContent.Dispose();
    }

    private static void PropagateAcrossAssistantGroup(JsonArray messages, ref int injected)
    {
        List<JsonObject> group = [];
        foreach (JsonNode? node in messages)
        {
            if (node is JsonObject message && message["role"]?.GetValue<string>() == "assistant")
            {
                group.Add(message);
                continue;
            }

            Propagate(group, ref injected);
            group.Clear();
        }

        Propagate(group, ref injected);
    }

    private static void Propagate(List<JsonObject> group, ref int injected)
    {
        string? reasoning = group
            .Select(message => message["reasoning_content"]?.GetValue<string>())
            .FirstOrDefault(value => !string.IsNullOrEmpty(value));
        if (string.IsNullOrEmpty(reasoning))
        {
            return;
        }

        foreach (JsonObject message in group)
        {
            if (!string.IsNullOrEmpty(message["reasoning_content"]?.GetValue<string>()))
            {
                continue;
            }

            message["reasoning_content"] = reasoning;
            injected++;
        }
    }

    protected override void OnReceivedResponse(PipelineMessage message, HttpResponseMessage httpResponse)
    {
        if (!httpResponse.IsSuccessStatusCode
            && httpResponse.Content is not null
            && logger?.IsEnabled(LogLevel.Warning) == true)
        {
            string body = httpResponse.Content.ReadAsStringAsync(message.CancellationToken).GetAwaiter().GetResult();
            logger?.LogWarning(
                "AI provider returned {StatusCode} for {RequestUri}: {ResponseBody}",
                httpResponse.StatusCode,
                httpResponse.RequestMessage?.RequestUri,
                body);
        }

        base.OnReceivedResponse(message, httpResponse);
    }
}
