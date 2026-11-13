using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Ai.Tests.Spikes;

// Scripted IChatClient shared by the agent probes: call 1 emits a tool call, later calls emit text.
// No network, no Docker.
internal sealed class ScriptedChatClient(
    string toolName,
    string callId,
    string toolPath,
    int startAtCall = 1) : IChatClient
{
    private int _calls = startAtCall - 1;

    public int Calls => Volatile.Read(ref _calls);

    public IReadOnlyList<ChatMessage> LastMessages { get; private set; } = [];

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        LastMessages = messages.ToList();
        int call = Interlocked.Increment(ref _calls);
        ChatMessage message = call == 1
            ? new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent(
                    callId,
                    toolName,
                    new Dictionary<string, object?> { ["path"] = toolPath, ["content"] = "hello" })])
            : new ChatMessage(ChatRole.Assistant, "done");

        return Task.FromResult(new ChatResponse(message));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);

        foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}