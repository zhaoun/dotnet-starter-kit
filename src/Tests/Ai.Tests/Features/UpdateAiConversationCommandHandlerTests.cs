using Ai.Tests.Support;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;
using Microsoft.EntityFrameworkCore;

using FSH.Modules.Ai;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Features;

public sealed class UpdateAiConversationCommandHandlerTests
{
    private readonly AiTestHarness _harness = new();

    private static readonly IOptions<AiOptions> Settings = Options.Create(new AiOptions());

    private static async Task<Guid> SeedAsync(AiDbContext db, string title = "original")
    {
        var conversation = AiConversation.Create(title, Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return conversation.Id;
    }

    [Fact]
    public async Task Handle_Should_Rename_And_Archive_In_One_Call()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);

        AiConversationDto dto = await new UpdateAiConversationCommandHandler(db, Settings).Handle(
            new UpdateAiConversationCommand(id, "  renamed  ", AiConversationStatus.Archived),
            CancellationToken.None);

        dto.Title.ShouldBe("renamed");
        dto.Status.ShouldBe(AiConversationStatus.Archived);
        dto.UpdatedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task Handle_Should_Restore_Without_Touching_The_Title()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db, "keep me");
        var handler = new UpdateAiConversationCommandHandler(db, Settings);
        await handler.Handle(
            new UpdateAiConversationCommand(id, null, AiConversationStatus.Archived), CancellationToken.None);

        AiConversationDto dto = await handler.Handle(
            new UpdateAiConversationCommand(id, null, AiConversationStatus.Active), CancellationToken.None);

        dto.Status.ShouldBe(AiConversationStatus.Active);
        dto.Title.ShouldBe("keep me", "a null title means leave it alone, not blank it");
    }

    [Fact]
    public async Task Handle_Should_Throw_NotFound_When_The_Conversation_Is_Missing()
    {
        await using AiDbContext db = _harness.CreateContext();

        NotFoundException ex = await Should.ThrowAsync<NotFoundException>(() =>
            new UpdateAiConversationCommandHandler(db, Settings)
                .Handle(new UpdateAiConversationCommand(Guid.CreateVersion7(), "x"), CancellationToken.None)
                .AsTask());

        ex.MessageKey.ShouldBe("Ai.ConversationNotFound");
    }
}
