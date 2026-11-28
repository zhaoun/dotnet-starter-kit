using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FSH.Modules.Ai.Services.Agent;

internal sealed class IterationLimitSummaryChatClient(
    IChatClient innerClient,
    int maxIterations) : DelegatingChatClient(innerClient)
{
    private const string LimitNotice =
        "The tool-iteration limit has been reached and tools are disabled. Give the brief wrap-up now: "
        + "state that the task is unfinished, give the next plan, and ask whether to continue.";

    private const string RetryNotice =
        "The previous wrap-up was empty. Output the brief wrap-up now: task unfinished, next plan, and ask whether to continue.";

    private static readonly ConditionalWeakTable<AgentRunContext, RunState> Runs = new();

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
        RunState? state = BeginCall(options);
        bool isLimitFinal = state is not null && IsLimitFinal(state, options);
        ChatOptions? effectiveOptions = options;
        if (isLimitFinal)
        {
            effectiveOptions = Notify(options);
            state!.Notified = true;
        }

        ChatResponse response = await InnerClient
            .GetResponseAsync(messages, effectiveOptions, cancellationToken)
            .ConfigureAwait(false);

        ObserveToolIteration(state, response.Messages.SelectMany(m => m.Contents));

        if (!isLimitFinal || state is null || HasAnswer(response.Messages)
            || HasToolOrApproval(response.Messages.SelectMany(m => m.Contents)) || state.RetryUsed)
        {
            return response;
        }

        state.RetryUsed = true;
        ChatResponse retry = await InnerClient
            .GetResponseAsync(messages, CreateRetryOptions(effectiveOptions), cancellationToken)
            .ConfigureAwait(false);
        retry.Usage = CombineUsage(response.Usage, retry.Usage);
        return retry;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        RunState? state = BeginCall(options);
        bool isLimitFinal = state is not null && IsLimitFinal(state, options);
        ChatOptions? effectiveOptions = options;
        if (isLimitFinal)
        {
            effectiveOptions = Notify(options);
            state!.Notified = true;
        }
        if (!isLimitFinal)
        {
            bool sawToolCall = false;
            await foreach (ChatResponseUpdate update in InnerClient
                .GetStreamingResponseAsync(messages, effectiveOptions, cancellationToken)
                .ConfigureAwait(false))
            {
                sawToolCall |= update.Contents.OfType<FunctionCallContent>().Any(c => !c.InformationalOnly);
                yield return update;
            }

            if (sawToolCall && state is not null)
            {
                state.ToolIterations++;
            }
            yield break;
        }

        List<ChatResponseUpdate> buffered = [];
        StringBuilder text = new();
        bool toolOrApproval = false;
        bool toolIteration = false;

        ExceptionDispatchInfo? failure = null;
        try
        {
            await foreach (ChatResponseUpdate update in InnerClient
                .GetStreamingResponseAsync(messages, effectiveOptions, cancellationToken)
                .ConfigureAwait(false))
            {
                buffered.Add(update);
                text.Append(update.Text);
                toolOrApproval |= HasToolOrApproval(update.Contents);
                toolIteration |= update.Contents.OfType<FunctionCallContent>().Any(c => !c.InformationalOnly);
            }
        }
        catch (Exception exception)
        {
            failure = ExceptionDispatchInfo.Capture(exception);
        }

        if (failure is not null)
        {
            foreach (ChatResponseUpdate update in buffered)
            {
                yield return update;
            }
            failure.Throw();
            yield break;
        }

        if (toolIteration)
        {
            state!.ToolIterations++;
        }

        if (!string.IsNullOrWhiteSpace(text.ToString()) || toolOrApproval || state!.RetryUsed)
        {
            foreach (ChatResponseUpdate update in buffered)
            {
                yield return update;
            }
            yield break;
        }

        state.RetryUsed = true;
        foreach (ChatResponseUpdate update in buffered.Where(u => u.Contents.OfType<UsageContent>().Any()))
        {
            yield return update;
        }

        await foreach (ChatResponseUpdate update in InnerClient
            .GetStreamingResponseAsync(messages, CreateRetryOptions(effectiveOptions), cancellationToken)
            .ConfigureAwait(false))
        {
            yield return update;
        }
    }

    private static RunState? BeginCall(ChatOptions? options)
    {
        AgentRunContext? context = AIAgent.CurrentRunContext;
        if (context is null)
        {
            return null;
        }

        RunState state = Runs.GetValue(context, _ => new RunState());
        state.Calls++;
        state.ToolsSeen |= options?.Tools?.OfType<AIFunctionDeclaration>().Any() == true;
        return state;
    }

    private bool IsLimitFinal(RunState state, ChatOptions? options) =>
        !state.Notified
        && state.Calls == maxIterations + 1
        && state.ToolIterations >= maxIterations
        && state.ToolsSeen
        && options?.Tools?.OfType<AIFunctionDeclaration>().Any() != true;

    private static ChatOptions Notify(ChatOptions? options)
    {
        ChatOptions notified = options?.Clone() ?? new ChatOptions();
        notified.Instructions = string.IsNullOrEmpty(notified.Instructions)
            ? LimitNotice
            : notified.Instructions + "\n\n" + LimitNotice;
        return notified;
    }

    private static ChatOptions CreateRetryOptions(ChatOptions? options)
    {
        ChatOptions retry = options?.Clone() ?? new ChatOptions();
        retry.Tools = [];
        retry.ToolMode = ChatToolMode.None;
        retry.MaxOutputTokens = retry.MaxOutputTokens is null or > 512 ? 512 : retry.MaxOutputTokens;
        retry.Instructions = string.IsNullOrEmpty(retry.Instructions)
            ? RetryNotice
            : retry.Instructions + "\n\n" + RetryNotice;
        return retry;
    }

    private static void ObserveToolIteration(RunState? state, IEnumerable<AIContent> contents)
    {
        if (state is not null && contents.OfType<FunctionCallContent>().Any(c => !c.InformationalOnly))
        {
            state.ToolIterations++;
        }
    }

    private static bool HasAnswer(IEnumerable<ChatMessage> messages) =>
        messages.SelectMany(m => m.Contents).OfType<TextContent>().Any(c => !string.IsNullOrWhiteSpace(c.Text));

    private static bool HasToolOrApproval(IEnumerable<AIContent> contents) =>
        contents.Any(c => c is FunctionCallContent or FunctionResultContent or ToolApprovalRequestContent);

    private static UsageDetails? CombineUsage(UsageDetails? first, UsageDetails? second)
    {
        if (second is null)
        {
            return first;
        }

        UsageDetails combined = first ?? new UsageDetails();
        combined.Add(second);
        return combined;
    }

#pragma warning disable CA2215 // The factory owns the cached provider; this decorator must not dispose it.
    protected override void Dispose(bool disposing)
    {
        // The cached provider is owned by AiChatClientFactory, not this per-run decorator.
    }
#pragma warning restore CA2215

    private sealed class RunState
    {
        public int Calls { get; set; }
        public int ToolIterations { get; set; }
        public bool ToolsSeen { get; set; }
        public bool Notified { get; set; }
        public bool RetryUsed { get; set; }
    }
}
