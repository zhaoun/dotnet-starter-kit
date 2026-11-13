using Ai.Tests.Spikes;
using Ai.Tests.Support;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Agent;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Ai.Tests.Services.Agent;

public sealed class AiTranscriptWriterTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public void Canonicalize_Should_Be_Order_Independent()
    {
        var a = new Dictionary<string, string> { ["isolation"] = "t:u", ["zone"] = "z" };
        var b = new Dictionary<string, string> { ["zone"] = "z", ["isolation"] = "t:u" };

        AiAgentSessionKeys.Canonicalize(a).ShouldBe(AiAgentSessionKeys.Canonicalize(b));
    }

    [Fact]
    public void Canonicalize_Should_Return_Empty_For_No_Partitions()
    {
        AiAgentSessionKeys.Canonicalize(null).ShouldBe(string.Empty);
        AiAgentSessionKeys.Canonicalize(new Dictionary<string, string>()).ShouldBe(string.Empty);
    }

    [Fact]
    public void Canonicalize_Should_Reject_An_Over_Long_Key_Rather_Than_Truncate()
    {
        var partitions = new Dictionary<string, string> { ["isolation"] = new string('x', 600) };

        Should.Throw<ArgumentException>(() => AiAgentSessionKeys.Canonicalize(partitions));
    }

    [Fact]
    public void Matches_Should_Treat_A_Null_Stored_Key_As_Empty()
    {
        AiAgentSessionKeys.Matches(null, string.Empty).ShouldBeTrue();
        AiAgentSessionKeys.Matches(null, "isolation=t:u").ShouldBeFalse();
        AiAgentSessionKeys.Matches("isolation=t:u", "isolation=t:u").ShouldBeTrue();
    }

    [Fact]
    public async Task WriteAsync_Should_Persist_Text_And_Tool_Rows()
    {
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        AgentSession session = await NewSessionAsync();
        var writer = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);

        await writer.WriteAsync(conversation.Id, session, Messages(), CancellationToken.None);

        db.ChangeTracker.Clear();
        List<AiMessage> rows = await db.AiMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id)
            .OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id)
            .ToListAsync();

        rows.Count.ShouldBe(3);
        rows[0].Role.ShouldBe(AiMessageRole.User);
        rows[1].Role.ShouldBe(AiMessageRole.Tool);
        rows[1].ToolName.ShouldBe("write_file");
        rows[2].Role.ShouldBe(AiMessageRole.ApprovalRequest);
    }

    [Fact]
    public async Task WriteAsync_Should_Store_The_Interrupt_Id_On_Approval_Rows()
    {
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        AgentSession session = await NewSessionAsync();
        await new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance).WriteAsync(conversation.Id, session, Messages(), CancellationToken.None);

        db.ChangeTracker.Clear();
        AiMessage approval = await db.AiMessages.AsNoTracking()
            .SingleAsync(m => m.Role == AiMessageRole.ApprovalRequest);

        // The frontend needs this to resume after a reload, when the live RUN_FINISHED event is gone.
        string payload = approval.Payload ?? string.Empty;
        payload.ShouldContain("ficc_call-1");
        approval.ToolCallId.ShouldBe("call-1");
    }

    [Fact]
    public async Task WriteAsync_Should_Not_Duplicate_Rows_When_Called_Twice()
    {
        // The history provider and the usage-accounting agent both call the writer for the same turn.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        AgentSession session = await NewSessionAsync();
        var writer = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);
        List<ChatMessage> messages = Messages();

        await writer.WriteAsync(conversation.Id, session, messages, CancellationToken.None);
        await writer.WriteAsync(conversation.Id, session, messages, CancellationToken.None);

        db.ChangeTracker.Clear();
        (await db.AiMessages.CountAsync(m => m.ConversationId == conversation.Id)).ShouldBe(3);
    }

    [Fact]
    public async Task WriteAsync_Should_Keep_Identical_Text_Sent_In_A_Later_Turn()
    {
        // Dedupe exists to stop the provider and the accounting agent writing the same turn twice.
        // It must not swallow a legitimately repeated message in a later turn.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        AgentSession session = await NewSessionAsync();
        var writer = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);
        List<ChatMessage> turn = [new ChatMessage(ChatRole.User, "hi")];

        await writer.WriteAsync(conversation.Id, session, turn, CancellationToken.None);
        // Same turn, second caller: deduped.
        await writer.WriteAsync(conversation.Id, session, turn, CancellationToken.None);

        db.ChangeTracker.Clear();
        (await db.AiMessages.CountAsync(m => m.ConversationId == conversation.Id)).ShouldBe(1);

        // A later turn that happens to say the same thing is a new message, not a duplicate.
        AiTranscriptWriter.BeginRun(session);
        await writer.WriteAsync(conversation.Id, session, turn, CancellationToken.None);

        db.ChangeTracker.Clear();
        (await db.AiMessages.CountAsync(m => m.ConversationId == conversation.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task WriteAsync_Should_Not_Duplicate_A_Tool_Row_Across_Runs()
    {
        // A tool call has a stable identity, so unlike text it must dedupe across runs too: a resumed
        // run replays the restored approval request, and a per-run scope would store a second card.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        AgentSession session = await NewSessionAsync();
        var writer = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);
        List<ChatMessage> turn =
        [
            new ChatMessage(ChatRole.Assistant, [new ToolApprovalRequestContent(
                "ficc_call-1",
                new FunctionCallContent("call-1", "write_file", new Dictionary<string, object?> { ["path"] = "a.txt" }))]),
        ];

        await writer.WriteAsync(conversation.Id, session, turn, CancellationToken.None);
        AiTranscriptWriter.BeginRun(session);
        await writer.WriteAsync(conversation.Id, session, turn, CancellationToken.None);

        db.ChangeTracker.Clear();
        (await db.AiMessages.CountAsync(m => m.ConversationId == conversation.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task WriteAsync_Should_Label_A_Result_Row_With_The_Tool_That_Ran()
    {
        // FunctionResultContent carries no name. Without looking it up from the call row the result
        // card in the UI is labelled "tool".
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        AgentSession session = await NewSessionAsync();
        var writer = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);

        await writer.WriteAsync(conversation.Id, session,
            [new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(
                "call-1", "write_file", new Dictionary<string, object?> { ["path"] = "a.txt" })])],
            CancellationToken.None);
        await writer.WriteAsync(conversation.Id, session,
            [new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call-1", "written")])],
            CancellationToken.None);

        db.ChangeTracker.Clear();
        string toolName = await db.AiMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id && m.Content == "written")
            .Select(m => m.ToolName!)
            .SingleAsync();

        toolName.ShouldBe("write_file");
    }

    [Fact]
    public async Task WriteAsync_Should_Store_Reasoning_With_The_Tool_Call()
    {
        // The replay needs it: a thinking-mode provider rejects a tool call sent back without the
        // reasoning that produced it.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        AgentSession session = await NewSessionAsync();
        var writer = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);

        await writer.WriteAsync(conversation.Id, session,
            [new ChatMessage(ChatRole.Assistant,
            [
                new TextReasoningContent("because the user asked"),
                new FunctionCallContent("call-1", "write_file", new Dictionary<string, object?> { ["path"] = "a.txt" }),
            ])],
            CancellationToken.None);

        db.ChangeTracker.Clear();
        string payload = await db.AiMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id && m.ToolCallId == "call-1")
            .Select(m => m.Payload!)
            .SingleAsync();

        payload.ShouldContain("because the user asked");
    }

    private static List<ChatMessage> Messages() =>
    [
        new ChatMessage(ChatRole.User, "write a.txt"),
        new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(
            "call-1", "write_file", new Dictionary<string, object?> { ["path"] = "a.txt" })]),
        new ChatMessage(ChatRole.Assistant, [new ToolApprovalRequestContent(
            "ficc_call-1",
            new FunctionCallContent("call-1", "write_file", new Dictionary<string, object?> { ["path"] = "a.txt" }))]),
    ];

    private static async Task<AgentSession> NewSessionAsync()
    {
        using ScriptedChatClient client = new("write_file", "call-1", "a.txt");
        AIAgent agent = client.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "writer-test",
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        });

        return await agent.CreateSessionAsync();
    }
}