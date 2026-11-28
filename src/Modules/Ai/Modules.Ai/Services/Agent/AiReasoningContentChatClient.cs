using System.Runtime.CompilerServices;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.AI;

namespace FSH.Modules.Ai.Services.Agent;

internal sealed class AiReasoningContentChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        return GetResponseCoreAsync(messages, options, cancellationToken);
    }

    private async Task<ChatResponse> GetResponseCoreAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ChatMessage> requestMessages = Materialize(messages);
        using AiReasoningContentScope scope = AiReasoningContentScope.Begin(requestMessages);
        return await InnerClient
            .GetResponseAsync(requestMessages, options, cancellationToken)
            .ConfigureAwait(false);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> requestMessages = Materialize(messages);
        using IDisposable scope = AiReasoningContentScope.Begin(requestMessages);
        await foreach (ChatResponseUpdate update in InnerClient
            .GetStreamingResponseAsync(requestMessages, options, cancellationToken)
            .ConfigureAwait(false))
        {
            yield return update;
        }
    }

    private static IReadOnlyList<ChatMessage> Materialize(IEnumerable<ChatMessage> messages) =>
        messages as IReadOnlyList<ChatMessage> ?? messages.ToList();

#pragma warning disable CA2215 // The factory owns the cached provider; this decorator must not dispose it.
    protected override void Dispose(bool disposing)
    {
        // The cached provider is owned by AiChatClientFactory.
    }
#pragma warning restore CA2215
}
