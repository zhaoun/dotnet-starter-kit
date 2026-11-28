using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

using FSH.Modules.Ai;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Features;

public sealed class UpdateAiConversationCommandHandlerTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly Guid _userId = Guid.CreateVersion7();

    private static readonly IOptions<AiOptions> Settings = Options.Create(new AiOptions());

    public UpdateAiConversationCommandHandlerTests()
    {
        _currentUser.GetUserId().Returns(_userId);
        _userService.HasPermissionAsync(_userId.ToString(), FSH.Modules.Ai.Contracts.Authorization.AiPermissions.Ai.Approve, Arg.Any<CancellationToken>())
            .Returns(true);
    }

    private async Task<Guid> SeedAsync(AiDbContext db, string title = "original")
    {
        var conversation = AiConversation.Create(title, _userId);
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

        AiConversationDto dto = await new UpdateAiConversationCommandHandler(db, Settings, _currentUser, _userService).Handle(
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
        var handler = new UpdateAiConversationCommandHandler(db, Settings, _currentUser, _userService);
        await handler.Handle(
            new UpdateAiConversationCommand(id, null, AiConversationStatus.Archived), CancellationToken.None);

        AiConversationDto dto = await handler.Handle(
            new UpdateAiConversationCommand(id, null, AiConversationStatus.Active), CancellationToken.None);

        dto.Status.ShouldBe(AiConversationStatus.Active);
        dto.Title.ShouldBe("keep me", "a null title means leave it alone, not blank it");
    }

    [Fact]
    public async Task Handle_Should_Persist_The_Approval_Mode()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);

        AiConversationDto dto = await new UpdateAiConversationCommandHandler(db, Settings, _currentUser, _userService).Handle(
            new UpdateAiConversationCommand(id, ApprovalMode: AiApprovalMode.AutoApprove),
            CancellationToken.None);

        dto.ApprovalMode.ShouldBe(AiApprovalMode.AutoApprove);
        AiConversation? stored = await db.AiConversations.AsNoTracking().SingleAsync(c => c.Id == id);
        stored.ShouldNotBeNull().ApprovalMode.ShouldBe(AiApprovalMode.AutoApprove);
    }

    [Fact]
    public async Task Handle_Should_Throw_Forbidden_When_AutoApprove_Is_Requested_Without_Approval_Permission()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        _userService.HasPermissionAsync(_userId.ToString(), FSH.Modules.Ai.Contracts.Authorization.AiPermissions.Ai.Approve, Arg.Any<CancellationToken>())
            .Returns(false);

        ForbiddenException ex = await Should.ThrowAsync<ForbiddenException>(() =>
            new UpdateAiConversationCommandHandler(db, Settings, _currentUser, _userService)
                .Handle(new UpdateAiConversationCommand(id, ApprovalMode: AiApprovalMode.AutoApprove), CancellationToken.None)
                .AsTask());

        ex.MessageKey.ShouldBe("Ai.ApprovalModeForbidden");
        AiConversation? stored = await db.AiConversations.AsNoTracking().SingleAsync(c => c.Id == id);
        stored.ApprovalMode.ShouldBe(AiApprovalMode.AskEveryTime);
    }

    [Fact]
    public async Task Handle_Should_Throw_NotFound_When_The_Conversation_Belongs_To_Another_User()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        _currentUser.GetUserId().Returns(Guid.CreateVersion7());

        await Should.ThrowAsync<NotFoundException>(() =>
            new UpdateAiConversationCommandHandler(db, Settings, _currentUser, _userService)
                .Handle(new UpdateAiConversationCommand(id, "x"), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Handle_Should_Throw_NotFound_When_The_Conversation_Is_Missing()
    {
        await using AiDbContext db = _harness.CreateContext();

        NotFoundException ex = await Should.ThrowAsync<NotFoundException>(() =>
            new UpdateAiConversationCommandHandler(db, Settings, _currentUser, _userService)
                .Handle(new UpdateAiConversationCommand(Guid.CreateVersion7(), "x"), CancellationToken.None)
                .AsTask());

        ex.MessageKey.ShouldBe("Ai.ConversationNotFound");
    }
}
