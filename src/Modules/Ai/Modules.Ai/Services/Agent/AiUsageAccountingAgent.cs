using System.Runtime.CompilerServices;
using System.Text;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// Records token spend and the partial answer for one run.
///
/// The save runs in a <c>finally</c> with <see cref="CancellationToken.None"/>: a caller who hits stop
/// still gets the partial answer in the transcript and the spent tokens in the ledger, because the
/// provider already billed for them.
///
/// Usage is accumulated by hand from <see cref="UsageContent"/>. A streaming
/// <see cref="AgentResponseUpdate"/> has no Usage property, and the framework's UsageAggregator is
/// experimental — three counters do not justify widening that surface.
/// </summary>
internal sealed class AiUsageAccountingAgent(
    AIAgent innerAgent,
    AiDbContext dbContext,
    ICurrentUser currentUser,
    AiAgentSessionContext sessionContext,
    AiTranscriptWriter writer) : DelegatingAIAgent(innerAgent)
{
    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        UsageDetails? usage = null;
        List<ChatMessage> produced = [];
        List<ChatMessage> input = [.. messages];
        AiTranscriptWriter.BeginRun(session);

        // Persist the question before calling the provider: the history provider's Store is skipped
        // when a run fails, so an aborted turn would otherwise lose the question entirely.
        await writer.WriteAsync(sessionContext.ConversationId, session, input, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            AgentResponse response = await InnerAgent.RunAsync(input, session, options, cancellationToken)
                .ConfigureAwait(false);
            usage = response.Usage;
            produced.AddRange(response.Messages);
            return response;
        }
        finally
        {
            await RecordAsync(session, usage, produced, CancellationToken.None).ConfigureAwait(false);
        }
    }

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        UsageDetails? usage = null;
        StringBuilder text = new();
        List<AIContent> toolContents = [];
        List<ChatMessage> input = [.. messages];
        AiTranscriptWriter.BeginRun(session);

        // Same reason as the non-streaming path: an aborted run must keep the question.
        await writer.WriteAsync(sessionContext.ConversationId, session, input, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            await foreach (AgentResponseUpdate update in InnerAgent
                .RunStreamingAsync(input, session, options, cancellationToken)
                .ConfigureAwait(false))
            {
                foreach (UsageContent content in update.Contents.OfType<UsageContent>())
                {
                    usage = Accumulate(usage, content.Details);
                }

                // Tool calls, results and approval requests only exist as stream contents — they are
                // not in the accumulated text, and the transcript needs them (the approval row carries
                // the interrupt id a reload depends on).
                toolContents.AddRange(update.Contents.Where(c => c is not TextContent and not UsageContent));

                if (!string.IsNullOrEmpty(update.Text))
                {
                    text.Append(update.Text);
                }

                yield return update;
            }
        }
        finally
        {
            List<ChatMessage> produced = [];
            if (text.Length > 0)
            {
                produced.Add(new ChatMessage(ChatRole.Assistant, text.ToString()));
            }

            if (toolContents.Count > 0)
            {
                produced.Add(new ChatMessage(ChatRole.Assistant, toolContents));
            }

            await RecordAsync(session, usage, produced, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static UsageDetails? Accumulate(UsageDetails? total, UsageDetails? next)
    {
        if (next is null)
        {
            return total;
        }

        if (total is null)
        {
            return next;
        }

        total.InputTokenCount = (total.InputTokenCount ?? 0) + (next.InputTokenCount ?? 0);
        total.OutputTokenCount = (total.OutputTokenCount ?? 0) + (next.OutputTokenCount ?? 0);
        total.CachedInputTokenCount = (total.CachedInputTokenCount ?? 0) + (next.CachedInputTokenCount ?? 0);
        return total;
    }

    private async Task RecordAsync(
        AgentSession? session,
        UsageDetails? usage,
        List<ChatMessage> produced,
        CancellationToken cancellationToken)
    {
        if (sessionContext.ConversationId == Guid.Empty)
        {
            return;
        }

        // The transcript writer dedupes, so a run the history provider already stored is not written twice.
        await writer.WriteAsync(sessionContext.ConversationId, session, produced, cancellationToken)
            .ConfigureAwait(false);

        Guid userId = currentUser.GetUserId();
        if (userId == Guid.Empty || (usage is null && produced.Count == 0))
        {
            return;
        }

        // A turn that produced an answer is recorded even when the provider reported no usage: the
        // vendor still billed for it, and a missing row would hide the turn from spend reporting.
        dbContext.AiTokenUsages.Add(AiTokenUsage.Record(
            userId,
            sessionContext.ConversationId,
            sessionContext.ModelId ?? string.Empty,
            (int)(usage?.InputTokenCount ?? 0),
            (int)(usage?.OutputTokenCount ?? 0),
            (int)(usage?.CachedInputTokenCount ?? 0)));

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}