using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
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