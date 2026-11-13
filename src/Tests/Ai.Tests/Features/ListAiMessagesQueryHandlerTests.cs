using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.ListAiMessages;
using NSubstitute;

namespace Ai.Tests.Features;

public sealed class ListAiMessagesQueryHandlerTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly Guid _userId = Guid.CreateVersion7();

    public ListAiMessagesQueryHandlerTests() => _currentUser.GetUserId().Returns(_userId);

    [Fact]
    public async Task Handle_Should_Return_The_Transcript_Oldest_First_Across_Pages()
    {
        // Arrange — a turn writes two rows in the same millisecond, so the Id tiebreaker is what keeps
        // the question ahead of its answer.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", _userId);
        conversation.AddMessage(AiMessageRole.User, "first");
        conversation.AddMessage(AiMessageRole.Assistant, "second");
        conversation.AddMessage(AiMessageRole.User, "third");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var handler = new ListAiMessagesQueryHandler(db, _currentUser);

        // Act
        PagedResponse<AiMessageDto> page1 = await handler.Handle(
            new ListAiMessagesQuery { ConversationId = conversation.Id, PageSize = 2 }, CancellationToken.None);
        PagedResponse<AiMessageDto> page2 = await handler.Handle(
            new ListAiMessagesQuery { ConversationId = conversation.Id, PageNumber = 2, PageSize = 2 },
            CancellationToken.None);

        // Assert
        page1.Items.Select(m => m.Content).ShouldBe(new[] { "first", "second" });
        page2.Items.Select(m => m.Content).ShouldBe(new[] { "third" });
        page1.TotalCount.ShouldBe(3);
        page1.TotalPages.ShouldBe(2);
        page1.HasNext.ShouldBeTrue();
    }

    [Fact]
    public async Task Handle_Should_Throw_NotFound_Rather_Than_Return_An_Empty_Transcript()
    {
        // An empty page and a gone conversation must not look the same to the chat UI.
        await using AiDbContext db = _harness.CreateContext();

        NotFoundException ex = await Should.ThrowAsync<NotFoundException>(() =>
            new ListAiMessagesQueryHandler(db, _currentUser)
                .Handle(new ListAiMessagesQuery { ConversationId = Guid.CreateVersion7() }, CancellationToken.None)
                .AsTask());

        ex.MessageKey.ShouldBe("Ai.ConversationNotFound");
    }

    [Fact]
    public async Task Handle_Should_Throw_NotFound_When_The_Conversation_Belongs_To_Another_User()
    {
        // Tool payloads widen what a transcript exposes, so tenant scoping alone is not enough:
        // a same-tenant caller must not read someone else's rows by guessing the id.
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        conversation.AddToolMessage(
            AiMessageRole.Tool, "write_file(path=a.txt)", "write_file", "call-1", """{"path":"a.txt"}""");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        NotFoundException ex = await Should.ThrowAsync<NotFoundException>(() =>
            new ListAiMessagesQueryHandler(db, _currentUser)
                .Handle(new ListAiMessagesQuery { ConversationId = conversation.Id }, CancellationToken.None)
                .AsTask());

        ex.MessageKey.ShouldBe("Ai.ConversationNotFound");
    }

    [Fact]
    public async Task Handle_Should_Carry_Tool_Payload_On_The_Dto()
    {
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", _userId);
        conversation.AddToolMessage(
            AiMessageRole.ApprovalRequest,
            "Approval required for tool call: write_file",
            "write_file",
            "call-1",
            """{"interruptId":"ficc_call-1"}""");
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        PagedResponse<AiMessageDto> page = await new ListAiMessagesQueryHandler(db, _currentUser)
            .Handle(new ListAiMessagesQuery { ConversationId = conversation.Id }, CancellationToken.None);

        AiMessageDto row = page.Items.Single();
        row.ToolName.ShouldBe("write_file");
        row.ToolCallId.ShouldBe("call-1");
        row.Payload.ShouldBe("""{"interruptId":"ficc_call-1"}""");
    }
}