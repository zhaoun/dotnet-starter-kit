using System.Runtime.CompilerServices;
using Ai.Tests.Spikes;
using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Agent;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using NSubstitute;

namespace Ai.Tests.Services.Agent;

public sealed class AiUsageAccountingAgentTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly Guid _userId = Guid.CreateVersion7();

    public AiUsageAccountingAgentTests() => _currentUser.GetUserId().Returns(_userId);

    [Fact]
    public async Task Streaming_Should_Accumulate_Usage_Across_Updates()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext context = new() { ConversationId = id, ModelId = "vendor-model" };

        using ScriptedStreamClient client = new(
            Text("hello "),
            Usage(10, 3, 1),
            Text("world"),
            Usage(4, 2, 0));
        AIAgent agent = Wrap(db, context, client);

        await foreach (AgentResponseUpdate _ in agent.RunStreamingAsync("hi", await agent.CreateSessionAsync()))
        {
            // Drain the stream; the ledger is written in the finally.
        }

        db.ChangeTracker.Clear();
        AiTokenUsage usage = await db.AiTokenUsages.AsNoTracking().SingleAsync(u => u.ConversationId == id);
        usage.InputTokens.ShouldBe(14);
        usage.OutputTokens.ShouldBe(5);
        usage.CachedReadTokens.ShouldBe(1);
        usage.Model.ShouldBe("vendor-model");
    }

    [Fact]
    public async Task Aborting_Should_Still_Record_The_Spend_And_The_Partial_Answer()
    {
        // The provider already billed for what it produced, so a caller who hits stop must not erase
        // the spend or the partial answer. The save runs with CancellationToken.None.
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext context = new() { ConversationId = id, ModelId = "vendor-model" };

        using ScriptedStreamClient client = new(
            Text("partial answer"),
            Usage(7, 5, 0),
            Abort());
        AIAgent agent = Wrap(db, context, client);

        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (AgentResponseUpdate _ in agent.RunStreamingAsync("hi", await agent.CreateSessionAsync()))
            {
                // Drain until the scripted abort.
            }
        });

        db.ChangeTracker.Clear();
        AiTokenUsage usage = await db.AiTokenUsages.AsNoTracking().SingleAsync(u => u.ConversationId == id);
        usage.InputTokens.ShouldBe(7);
        usage.OutputTokens.ShouldBe(5);

        List<AiMessage> rows = await db.AiMessages.AsNoTracking()
            .Where(m => m.ConversationId == id && m.Role == AiMessageRole.Assistant)
            .ToListAsync();
        rows.ShouldContain(m => m.Content == "partial answer");

        // The question must survive an abort too: the provider's Store is skipped on failure, so
        // nothing else would have written it.
        (await db.AiMessages.CountAsync(m => m.ConversationId == id && m.Role == AiMessageRole.User))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Limit_summary_abort_should_record_the_partial_summary_and_usage()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext context = new() { ConversationId = id, ModelId = "vendor-model" };
        using CancellationTokenSource cancellation = new();
        using ScriptedChatClient client = new(
            "read_file",
            "call-1",
            "a.txt",
            toolIterations: 1,
            streamingSummaryFailure: new OperationCanceledException(),
            summaryUsage: new UsageDetails { InputTokenCount = 9, OutputTokenCount = 4 },
            streamingSummaryCancellation: cancellation);
        using IterationLimitSummaryChatClient wrapper = new(client, maxIterations: 1);
        AIAgent inner = wrapper.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "accounting-limit-test",
            ChatOptions = new ChatOptions
            {
                Tools =
                [
                    AIFunctionFactory.Create(
                        (string path, string content) => "read",
                        "read_file",
                        "Reads a test file."),
                ],
            },
            MaximumIterationsPerRequest = 1,
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        });
        var writer = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);
        AIAgent agent = new AiUsageAccountingAgent(inner, db, _currentUser, context, writer);

        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (AgentResponseUpdate _ in agent.RunStreamingAsync("hi", await agent.CreateSessionAsync(), cancellationToken: cancellation.Token))
            {
                // Drain until the scripted cancellation.
            }
        });

        cancellation.IsCancellationRequested.ShouldBeTrue();
        db.ChangeTracker.Clear();
        AiTokenUsage usage = await db.AiTokenUsages.AsNoTracking().SingleAsync(u => u.ConversationId == id);
        usage.InputTokens.ShouldBe(9);
        usage.OutputTokens.ShouldBe(4);
        List<AiMessage> rows = await db.AiMessages.AsNoTracking()
            .Where(m => m.ConversationId == id && m.Role == AiMessageRole.Assistant)
            .ToListAsync();
        rows.ShouldContain(m => m.Content == "partial");
    }

    private AiUsageAccountingAgent Wrap(AiDbContext db, AiAgentSessionContext context, IChatClient client) =>
        new(BuildInner(client), db, _currentUser, context, new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance));

    private static HarnessAgent BuildInner(IChatClient client) =>
        client.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "accounting-test",
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        });

    private static ChatResponseUpdate Text(string text) => new(ChatRole.Assistant, text);

    private static ChatResponseUpdate Usage(long input, long output, long cached)
    {
        var update = new ChatResponseUpdate(ChatRole.Assistant, new List<AIContent>());
        update.Contents.Add(new UsageContent(new UsageDetails
        {
            InputTokenCount = input,
            OutputTokenCount = output,
            CachedInputTokenCount = cached,
        }));
        return update;
    }

    private static ChatResponseUpdate Abort() => new(ChatRole.Assistant, new List<AIContent>());

    private async Task<Guid> SeedAsync(AiDbContext db)
    {
        var conversation = AiConversation.Create("t", _userId);
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return conversation.Id;
    }

    // Yields the scripted updates; an update carrying no content and marked as the abort sentinel
    // throws instead, which is how a caller cancelling mid-stream reaches the finally.
    private sealed class ScriptedStreamClient(params ChatResponseUpdate[] updates) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (ChatResponseUpdate update in updates)
            {
                await Task.Yield();
                if (update.Contents.Count == 0 && string.IsNullOrEmpty(update.Text))
                {
                    throw new OperationCanceledException();
                }

                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}