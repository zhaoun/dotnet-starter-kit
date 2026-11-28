using Ai.Tests.Spikes;
using Ai.Tests.Support;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Agent;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services.Agent;

// MAAI001: the InvokingContext/InvokedContext constructors are experimental. Scoped to this class.
#pragma warning disable MAAI001
public sealed class AiChatHistoryProviderTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public async Task ProvideChatHistoryAsync_Should_Replay_A_Tool_Call_Before_Its_Result()
    {
        // With a custom provider the session carries no messages, so this replay IS the model's
        // context. Dropping the assistant message that requested the tool leaves an orphaned tool
        // result, which OpenAI-compatible providers reject with HTTP 400.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        conversation.AddMessage(AiMessageRole.User, "write a.txt");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "write_file(path=a.txt)", "write_file", "call-1",
            """{"kind":"toolCall","arguments":{"path":"a.txt"}}""");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "written", "write_file", "call-1",
            """{"kind":"toolResult","result":"written"}""");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiAgentSessionContext context = new() { ConversationId = conversation.Id };
        var provider = new AiChatHistoryProvider(
            db, Options.Create(new AiOptions { HistoryMessageLimit = 20 }), context, Writer(db));

        List<ChatMessage> history = [.. await provider.InvokingAsync(
            new ChatHistoryProvider.InvokingContext(Agent(), await SessionAsync(), []), CancellationToken.None)];

        history.Count.ShouldBe(3);
        history[0].Role.ShouldBe(ChatRole.User);
        history[1].Role.ShouldBe(ChatRole.Assistant);
        history[1].Contents.OfType<FunctionCallContent>().Single().CallId.ShouldBe("call-1");
        history[2].Role.ShouldBe(ChatRole.Tool);
        history[2].Contents.OfType<FunctionResultContent>().Single().CallId.ShouldBe("call-1");
    }

    [Fact]
    public async Task ProvideChatHistoryAsync_Should_Restore_Reasoning_On_A_Replayed_Tool_Call()
    {
        // A thinking-mode provider rejects a replayed tool call whose reasoning_content is missing:
        // "The reasoning_content in the thinking mode must be passed back to the API."
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        conversation.AddToolMessage(
            AiMessageRole.Tool, "write_file(path=a.txt)", "write_file", "call-1",
            """{"kind":"toolCall","arguments":{"path":"a.txt"},"reasoning":"because the user asked"}""");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiAgentSessionContext context = new() { ConversationId = conversation.Id };
        var provider = new AiChatHistoryProvider(
            db, Options.Create(new AiOptions()), context, Writer(db));

        List<ChatMessage> history = [.. await provider.InvokingAsync(
            new ChatHistoryProvider.InvokingContext(Agent(), await SessionAsync(), []), CancellationToken.None)];

        ChatMessage assistant = history.Single(m => m.Role == ChatRole.Assistant);
        assistant.Contents.OfType<TextReasoningContent>().Single().Text.ShouldBe("because the user asked");
        assistant.Contents[0].ShouldBeOfType<TextReasoningContent>();
        assistant.Contents.OfType<FunctionCallContent>().Single().CallId.ShouldBe("call-1");
    }

    [Fact]
    public async Task ProvideChatHistoryAsync_Should_Restore_Reasoning_On_A_Tool_Call_Already_In_The_Request()
    {
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        conversation.AddToolMessage(
            AiMessageRole.Tool, "write_file(path=a.txt)", "write_file", "call-1",
            """{"kind":"toolCall","arguments":{"path":"a.txt"},"reasoning":"because the user asked"}""");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiAgentSessionContext context = new() { ConversationId = conversation.Id };
        var provider = new AiChatHistoryProvider(
            db, Options.Create(new AiOptions()), context, Writer(db));
        ChatMessage request = new(ChatRole.Assistant,
            [new FunctionCallContent("call-1", "write_file", new Dictionary<string, object?> { ["path"] = "a.txt" })]);

        List<ChatMessage> history = [.. await provider.InvokingAsync(
            new ChatHistoryProvider.InvokingContext(Agent(), await SessionAsync(), [request]), CancellationToken.None)];

        request.Contents[0].ShouldBeOfType<TextReasoningContent>().Text.ShouldBe("because the user asked");
        history.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .Single().CallId.ShouldBe("call-1");
    }

    [Fact]
    public async Task ProvideChatHistoryAsync_Should_Drop_A_Leading_Partial_Tool_Group()
    {
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        conversation.AddMessage(AiMessageRole.User, "old question");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "first(a)", "first", "call-1",
            """{"kind":"toolCall","arguments":{"value":"a"}}""");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "second(b)", "second", "call-2",
            """{"kind":"toolCall","arguments":{"value":"b"}}""");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "first result", "first", "call-1",
            """{"kind":"toolResult","result":"first result"}""");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "second result", "second", "call-2",
            """{"kind":"toolResult","result":"second result"}""");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "third(c)", "third", "call-3",
            """{"kind":"toolCall","arguments":{"value":"c"}}""");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "third result", "third", "call-3",
            """{"kind":"toolResult","result":"third result"}""");
        conversation.AddMessage(AiMessageRole.User, "new question");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiAgentSessionContext context = new() { ConversationId = conversation.Id };
        var provider = new AiChatHistoryProvider(
            db, Options.Create(new AiOptions { HistoryMessageLimit = 6 }), context, Writer(db));

        List<ChatMessage> history = [.. await provider.InvokingAsync(
            new ChatHistoryProvider.InvokingContext(Agent(), await SessionAsync(), []), CancellationToken.None)];

        history.Select(m => m.Text).Where(text => !string.IsNullOrEmpty(text)).ShouldBe(["new question"]);
        history.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .Single().CallId.ShouldBe("call-3");
        history.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .Single().CallId.ShouldBe("call-3");
    }

    [Fact]
    public async Task ProvideChatHistoryAsync_Should_Skip_Rows_The_Request_Already_Carries()
    {
        // The accounting agent persists the question before the run, so replaying it would send it
        // twice. The skip is scoped to the request, not to the run: a later model call in the same
        // run still needs the tool call an earlier iteration produced.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        conversation.AddMessage(AiMessageRole.User, "the question");
        conversation.AddToolMessage(
            AiMessageRole.Tool, "read_file(path=a.txt)", "read_file", "call-earlier",
            """{"kind":"toolCall","arguments":{"path":"a.txt"}}""");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiAgentSessionContext context = new() { ConversationId = conversation.Id };
        var provider = new AiChatHistoryProvider(
            db, Options.Create(new AiOptions()), context, Writer(db));

        ChatMessage request = new(ChatRole.User, "the question");
        List<ChatMessage> history = [.. await provider.InvokingAsync(
            new ChatHistoryProvider.InvokingContext(Agent(), await SessionAsync(), requestMessages: [request]),
            CancellationToken.None)];

        // InvokingAsync returns history plus the request, so the question must appear exactly once:
        // replaying the persisted row on top of the request would send it twice.
        history.Count(m => m.Text == "the question").ShouldBe(1);
        history.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .Single().CallId.ShouldBe("call-earlier");
    }

    [Fact]
    public async Task InvokedAsync_Should_Not_Store_Messages_That_Came_From_History()
    {
        // Without the source attribution the base request filter would let every replayed row be
        // written back, duplicating the transcript on each turn.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiAgentSessionContext context = new() { ConversationId = conversation.Id };
        var provider = new AiChatHistoryProvider(
            db, Options.Create(new AiOptions()), context, Writer(db));

        ChatMessage replayed = new(ChatRole.User, "replayed from history");
        replayed.AdditionalProperties ??= [];
        replayed.AdditionalProperties[AgentRequestMessageSourceAttribution.AdditionalPropertiesKey] =
            new AgentRequestMessageSourceAttribution(
                AgentRequestMessageSourceType.ChatHistory, nameof(AiChatHistoryProvider));

        AIAgent agent = Agent();
        AgentSession session = await SessionAsync();

        await provider.InvokedAsync(
            new ChatHistoryProvider.InvokedContext(
                agent, session, [replayed, new ChatMessage(ChatRole.User, "new question")], []),
            CancellationToken.None);

        db.ChangeTracker.Clear();
        List<string> stored = await db.AiMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id)
            .Select(m => m.Content)
            .ToListAsync();

        stored.ShouldBe(["new question"]);
    }

    [Fact]
    public async Task A_run_should_send_the_question_to_the_model_exactly_once()
    {
        // The accounting agent persists the question before the inner agent runs, and the provider
        // then replays from the database. Without care the model receives the same question twice.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiAgentSessionContext context = new() { ConversationId = conversation.Id, ModelId = "probe-model" };
        var provider = new AiChatHistoryProvider(
            db, Options.Create(new AiOptions()), context, Writer(db));

        using ScriptedChatClient client = new("write_file", "call-1", "a.txt");
        HarnessAgent inner = client.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "dup-test",
            ChatHistoryProvider = provider,
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        });

        var accounting = new AiUsageAccountingAgent(
            inner, db, CurrentUser(), context, Writer(db));

        AgentSession session = await accounting.CreateSessionAsync();
        await accounting.RunAsync("the question", session);

        int occurrences = client.LastMessages
            .SelectMany(m => m.Contents)
            .OfType<TextContent>()
            .Count(t => t.Text == "the question");

        occurrences.ShouldBe(1);
    }

    private static FSH.Framework.Core.Context.ICurrentUser CurrentUser()
    {
        var user = NSubstitute.Substitute.For<FSH.Framework.Core.Context.ICurrentUser>();
        user.GetUserId().Returns(Guid.CreateVersion7());
        return user;
    }

    private static AiTranscriptWriter Writer(AiDbContext db) =>
        new(db, NullLogger<AiTranscriptWriter>.Instance);

#pragma warning disable CA2000 // Ownership transfers to the agent, which the test owns.
    private static HarnessAgent Agent()
    {
        ScriptedChatClient client = new("write_file", "call-1", "a.txt");
        return client.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "history-test",
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        });
    }
#pragma warning restore CA2000

    private static async Task<AgentSession> SessionAsync() => await Agent().CreateSessionAsync();
}
#pragma warning restore MAAI001