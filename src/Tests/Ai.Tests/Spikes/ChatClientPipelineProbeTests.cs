using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Agent;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Ai.Tests.Spikes;

// WP0 地基探针：若 chat completions 回传 ConversationId，框架会认为服务端自管历史，
// 我们注册的 ChatHistoryProvider 会被静默弃用（ClearOnChatHistoryProviderConflict=false 也救不回来）。
public sealed class ChatClientPipelineProbeTests
{
    private const string CompletionJson = """
        {
          "id": "chatcmpl-probe",
          "object": "chat.completion",
          "created": 1700000000,
          "model": "probe-model",
          "choices": [
            { "index": 0, "message": { "role": "assistant", "content": "hello" }, "finish_reason": "stop" }
          ],
          "usage": { "prompt_tokens": 3, "completion_tokens": 2, "total_tokens": 5 }
        }
        """;

    private const string StreamingCompletion = """
        data: {"id":"chatcmpl-probe","object":"chat.completion.chunk","created":1700000000,"model":"probe-model","choices":[{"index":0,"delta":{"role":"assistant","content":"hello"},"finish_reason":null}]}

        data: {"id":"chatcmpl-probe","object":"chat.completion.chunk","created":1700000000,"model":"probe-model","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

        data: [DONE]

        """;

    [Fact]
    public async Task AsIChatClient_should_not_report_a_conversation_id_for_chat_completions()
    {
        using StubHandler handler = new(CompletionJson);
        using HttpClient http = new(handler);
        OpenAIClient client = new(
            new ApiKeyCredential("probe-key"),
            new OpenAIClientOptions
            {
                Endpoint = new Uri("https://probe.invalid/v1"),
                Transport = new HttpClientPipelineTransport(http),
            });

        IChatClient chat = client.GetChatClient("probe-model").AsIChatClient();

        ChatResponse response = await chat.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        response.ConversationId.ShouldBeNull();
        response.Text.ShouldBe("hello");
    }

    [Fact]
    public async Task AsIChatClient_should_send_reasoning_content_with_a_replayed_tool_call()
    {
        string? payload = null;
        using CapturingHandler handler = new(
            body => payload = body, StreamingCompletion, "text/event-stream");
        using HttpClient http = new(handler);
        OpenAIClient client = new(
            new ApiKeyCredential("probe-key"),
            new OpenAIClientOptions
            {
                Endpoint = new Uri("https://probe.invalid/v1"),
                Transport = new AiReasoningPipelineTransport(http),
            });

        using AiReasoningContentChatClient chat = new(
            client.GetChatClient("probe-model").AsIChatClient());
        ChatMessage preamble = new(ChatRole.Assistant, "I will load the required skills.");
        ChatMessage assistant = new(ChatRole.Assistant,
        [
            new TextReasoningContent("because the user asked"),
            new FunctionCallContent("call-1", "write_file",
                new Dictionary<string, object?> { ["path"] = "a.txt" }),
        ]);
        ChatMessage tool = new(ChatRole.Tool, [new FunctionResultContent("call-1", "written")]);

        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in chat
            .GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "write a.txt"), preamble, assistant, tool])
            .ConfigureAwait(false))
        {
            updates.Add(update);
        }

        updates.ShouldNotBeEmpty();

        string body = payload ?? throw new InvalidOperationException("The provider request was not captured.");
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement[] wireMessages = document.RootElement.GetProperty("messages")
            .EnumerateArray().ToArray();
        JsonElement replayed = wireMessages.First(message =>
            message.GetProperty("role").GetString() == "assistant"
            && message.TryGetProperty("tool_calls", out _));
        JsonElement preambleMessage = wireMessages.First(message =>
            message.GetProperty("role").GetString() == "assistant"
            && !message.TryGetProperty("tool_calls", out _));
        replayed.TryGetProperty("reasoning_content", out JsonElement reasoning).ShouldBeTrue(body);
        reasoning.GetString().ShouldBe("because the user asked");
        preambleMessage.GetProperty("reasoning_content").GetString().ShouldBe("because the user asked");
        replayed.GetProperty("tool_calls")[0].GetProperty("id").GetString().ShouldBe("call-1");
    }

    private sealed class CapturingHandler(Action<string> capture, string body, string contentType)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpContent content = request.Content ?? throw new InvalidOperationException("The request has no body.");
            capture(await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, contentType),
                RequestMessage = request,
            };
        }
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            };

            return Task.FromResult(response);
        }
    }
}