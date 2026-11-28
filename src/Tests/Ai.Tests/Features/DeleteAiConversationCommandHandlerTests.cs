using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.DeleteAiConversation;
using FSH.Modules.Ai.Localization;
using Mediator;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Ai.Tests.Features;

public sealed class DeleteAiConversationCommandHandlerTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly Guid _userId = Guid.CreateVersion7();

    public DeleteAiConversationCommandHandlerTests()
    {
        _currentUser.GetUserId().Returns(_userId);
    }

    private async Task<Guid> SeedConversationAsync(AiDbContext db)
    {
        var conversation = AiConversation.Create("t", _userId);
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return conversation.Id;
    }

    [Fact]
    public async Task Handle_Should_Soft_Delete_Rather_Than_Destroy_The_Row()
    {
        // Arrange — the interceptor is what converts Remove into an IsDeleted flip, and it comes from
        // DI in production, so a hand-built context needs it attached explicitly.
        _currentUser.IsAuthenticated().Returns(true);
        await using AiDbContext db = _harness.CreateContext(
            withAuditInterceptor: true, currentUser: _currentUser);
        Guid id = await SeedConversationAsync(db);
        var handler = new DeleteAiConversationCommandHandler(db, _currentUser);

        // Act
        Unit result = await handler.Handle(new DeleteAiConversationCommand(id), CancellationToken.None);

        // Assert
        result.ShouldBe(Unit.Value);
        AiConversation? row = await db.AiConversations.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        row.ShouldNotBeNull("a user-facing delete must be a soft delete — the transcript is recoverable");
        row.IsDeleted.ShouldBeTrue();
        row.DeletedOnUtc.ShouldNotBeNull();
        row.DeletedBy.ShouldNotBeNull();
    }

    [Fact]
    public async Task Handle_Should_Hide_The_Conversation_From_A_Second_Delete()
    {
        await using AiDbContext db = _harness.CreateContext(withAuditInterceptor: true);
        Guid id = await SeedConversationAsync(db);
        var handler = new DeleteAiConversationCommandHandler(db, _currentUser);

        await handler.Handle(new DeleteAiConversationCommand(id), CancellationToken.None);

        await Should.ThrowAsync<NotFoundException>(
            () => handler.Handle(new DeleteAiConversationCommand(id), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Handle_Should_Throw_A_Localized_NotFound_When_The_Conversation_Is_Missing()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid missing = Guid.CreateVersion7();

        // Act
        NotFoundException ex = await Should.ThrowAsync<NotFoundException>(() =>
            new DeleteAiConversationCommandHandler(db, _currentUser)
                .Handle(new DeleteAiConversationCommand(missing), CancellationToken.None).AsTask());

        // Assert
        ex.MessageKey.ShouldBe("Ai.ConversationNotFound");
        ex.ResourceSource.ShouldBe(typeof(AiResources));
    }

    [Fact]
    public async Task Handle_Should_Not_Delete_Another_Users_Conversation()
    {
        await using AiDbContext db = _harness.CreateContext(withAuditInterceptor: true, currentUser: _currentUser);
        Guid id = await SeedConversationAsync(db);
        _currentUser.GetUserId().Returns(Guid.CreateVersion7());

        await Should.ThrowAsync<NotFoundException>(() => new DeleteAiConversationCommandHandler(db, _currentUser)
            .Handle(new DeleteAiConversationCommand(id), CancellationToken.None).AsTask());

        AiConversation? row = await db.AiConversations.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        row.ShouldNotBeNull().IsDeleted.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_Not_Delete_Another_Tenants_Conversation()
    {
        // Arrange
        Guid id;
        await using (AiDbContext writer = _harness.CreateContext(AiTestHarness.TenantA))
        {
            id = await SeedConversationAsync(writer);
        }

        // Act — a second context bound to the other tenant, over the same database.
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantB);
        await Should.ThrowAsync<NotFoundException>(() => new DeleteAiConversationCommandHandler(db, _currentUser)
            .Handle(new DeleteAiConversationCommand(id), CancellationToken.None).AsTask());

        // Assert — the row is untouched, not soft-deleted.
        AiConversation? row = await db.AiConversations.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        row.ShouldNotBeNull();
        row.IsDeleted.ShouldBeFalse();
    }
}
