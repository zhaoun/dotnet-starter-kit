using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Ai.Tests.Spikes;

// Scripted IChatClient shared by the agent probes: tool iterations emit calls, later calls emit text.
// No network, no Docker.
internal sealed class ScriptedChatClient(
    string toolName,
    string callId,
    string toolPath,
    int startAtCall = 1,
    int toolIterations = 1,
    string summary = "done",
    bool blankSummary = false,
    Exception? streamingSummaryFailure = null,
    UsageDetails? summaryUsage = null,
    CancellationTokenSource? streamingSummaryCancellation = null) : IChatClient
{
    private int _calls = startAtCall - 1;

    public int Calls => Volatile.Read(ref _calls);

    public IReadOnlyList<ChatMessage> LastMessages { get; private set; } = [];

    public ChatOptions? LastOptions { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        int call = BeginCall(messages, options);
        return Task.FromResult(new ChatResponse(CreateMessage(call)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        int call = BeginCall(messages, options);
        if (streamingSummaryFailure is not null && call > toolIterations)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "partial");
            if (summaryUsage is not null)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(summaryUsage)]);
            }
            if (streamingSummaryCancellation is not null)
            {
                await streamingSummaryCancellation.CancelAsync();
                throw new OperationCanceledException(streamingSummaryCancellation.Token);
            }
            throw streamingSummaryFailure;
        }

        ChatResponse response = new(CreateMessage(call));
        foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    private int BeginCall(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        LastMessages = messages.ToList();
        LastOptions = options;
        return Interlocked.Increment(ref _calls);
    }

    private ChatMessage CreateMessage(int call)
    {
        string currentCallId = call == 1 ? callId : $"{callId}-{call}";
        string summaryText = blankSummary ? "" : summary;
        return call <= toolIterations
            ? new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent(
                    currentCallId,
                    toolName,
                    new Dictionary<string, object?> { ["path"] = toolPath, ["content"] = "hello" })])
            : new ChatMessage(ChatRole.Assistant, summaryText);
    }
}
