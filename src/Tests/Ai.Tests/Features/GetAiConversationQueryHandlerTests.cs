using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiConversation;
using FSH.Modules.Ai.Localization;
using Microsoft.EntityFrameworkCore;
using FSH.Modules.Ai;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Features;

public sealed class GetAiConversationQueryHandlerTests
{
    private readonly AiTestHarness _harness = new();

    private static readonly IOptions<AiOptions> Settings = Options.Create(new AiOptions());
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly Guid _userId = Guid.CreateVersion7();

    public GetAiConversationQueryHandlerTests() => _currentUser.GetUserId().Returns(_userId);

    private async Task<Guid> SeedConversationAsync(AiDbContext db, string title = "t", Guid? ownerId = null)
    {
        var conversation = AiConversation.Create(title, ownerId ?? _userId);
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return conversation.Id;
    }

    [Fact]
    public async Task Handle_Should_Return_The_Dto_With_The_Message_Count()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedConversationAsync(db, "Quarterly report");
        db.AiMessages.Add(AiMessage.Create(id, AiMessageRole.User, "hello", 10, 0));
        db.AiMessages.Add(AiMessage.Create(id, AiMessageRole.Assistant, "hi", 10, 7));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var handler = new GetAiConversationQueryHandler(db, _currentUser, Settings);

        // Act
        AiConversationDto dto = await handler.Handle(new GetAiConversationQuery(id), CancellationToken.None);

        // Assert
        dto.Id.ShouldBe(id);
        dto.Title.ShouldBe("Quarterly report");
        dto.Status.ShouldBe(AiConversationStatus.Active);
        dto.MessageCount.ShouldBe(2);
    }

    [Fact]
    public async Task Handle_Should_Not_Count_Another_Conversations_Messages()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid mine = await SeedConversationAsync(db, "mine");
        Guid other = await SeedConversationAsync(db, "other");
        db.AiMessages.Add(AiMessage.Create(other, AiMessageRole.User, "not mine", 0, 0));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        AiConversationDto dto = await new GetAiConversationQueryHandler(db, _currentUser, Settings)
            .Handle(new GetAiConversationQuery(mine), CancellationToken.None);

        dto.MessageCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_Should_Throw_A_Localized_NotFound_When_The_Conversation_Is_Missing()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid missing = Guid.CreateVersion7();
        var handler = new GetAiConversationQueryHandler(db, _currentUser, Settings);

        // Act
        NotFoundException ex = await Should.ThrowAsync<NotFoundException>(
            () => handler.Handle(new GetAiConversationQuery(missing), CancellationToken.None).AsTask());

        // Assert
        ex.MessageKey.ShouldBe("Ai.ConversationNotFound");
        ex.ResourceSource.ShouldBe(typeof(AiResources));
        ex.MessageArgs.ShouldContain(a => Equals(a, missing));
    }

    [Fact]
    public async Task Handle_Should_Not_Return_A_Soft_Deleted_Conversation()
    {
        // Arrange — the audit interceptor is what turns Remove into an IsDeleted flip, and a
        // hand-built context does not get it from DI, so attach it explicitly.
        await using AiDbContext db = _harness.CreateContext(withAuditInterceptor: true);
        Guid id = await SeedConversationAsync(db);
        var stored = await db.AiConversations.FirstAsync(c => c.Id == id);
        db.AiConversations.Remove(stored);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Act & Assert — the soft-delete query filter hides the row, so this is a 404, not a leak.
        await Should.ThrowAsync<NotFoundException>(() => new GetAiConversationQueryHandler(db, _currentUser, Settings)
            .Handle(new GetAiConversationQuery(id), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Handle_Should_Not_Return_Another_Tenants_Conversation()
    {
        // Arrange — Finbuckle binds the tenant when the context is constructed, so "read as another
        // tenant" means a second context over the same in-memory database.
        await using (AiDbContext writer = _harness.CreateContext(AiTestHarness.TenantA))
        {
            await SeedConversationAsync(writer);
        }

        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantB);
        Guid id = await db.AiConversations.IgnoreQueryFilters()
            .Select(c => c.Id).SingleAsync();

        // Act & Assert
        await Should.ThrowAsync<NotFoundException>(() => new GetAiConversationQueryHandler(db, _currentUser, Settings)
            .Handle(new GetAiConversationQuery(id), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Handle_Should_Not_Return_Another_Users_Conversation_In_The_Same_Tenant()
    {
        // Tenant scoping is not ownership: the agent session and tool payloads on this row belong to
        // one user, so a same-tenant caller guessing the id gets a 404.
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedConversationAsync(db, "theirs", Guid.CreateVersion7());

        NotFoundException ex = await Should.ThrowAsync<NotFoundException>(
            () => new GetAiConversationQueryHandler(db, _currentUser, Settings)
                .Handle(new GetAiConversationQuery(id), CancellationToken.None).AsTask());

        ex.MessageKey.ShouldBe("Ai.ConversationNotFound");
    }
}
