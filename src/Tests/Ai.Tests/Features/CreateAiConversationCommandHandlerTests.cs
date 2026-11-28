using System.Net;
using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Ai.Tests.Features;

public sealed class CreateAiConversationCommandHandlerTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly Guid _userId = Guid.CreateVersion7();

    private CreateAiConversationCommandHandler CreateHandler(AiDbContext db) => new(db, _currentUser, _userService);

    [Fact]
    public async Task Handle_Should_Persist_The_Conversation_And_Return_Its_Id()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(_userId);
        var handler = CreateHandler(db);

        // Act
        Guid id = await handler.Handle(new CreateAiConversationCommand("Quarterly report"), CancellationToken.None);

        // Assert
        id.ShouldNotBe(Guid.Empty);
        AiConversation? stored = await db.AiConversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        stored.ShouldNotBeNull();
        stored.Title.ShouldBe("Quarterly report");
        stored.Status.ShouldBe(AiConversationStatus.Active);
        stored.CreatedByUserId.ShouldBe(_userId);
    }

    [Fact]
    public async Task Handle_Should_Use_The_Default_Title_When_None_Is_Given()
    {
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(_userId);

        Guid id = await CreateHandler(db).Handle(new CreateAiConversationCommand(), CancellationToken.None);

        AiConversation? stored = await db.AiConversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        stored.ShouldNotBeNull();
        stored.Title.ShouldBe(AiConversation.DefaultTitle);
    }

    [Fact]
    public async Task Handle_Should_Throw_A_Localized_Unauthorized_When_The_Caller_Is_Anonymous()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(Guid.Empty);
        var handler = CreateHandler(db);

        // Act
        CustomException ex = await Should.ThrowAsync<CustomException>(
            () => handler.Handle(new CreateAiConversationCommand("t"), CancellationToken.None).AsTask());

        // Assert
        ex.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ex.MessageKey.ShouldBe("Ai.CreatorRequired");
        ex.ResourceSource.ShouldBe(typeof(AiResources));
        (await db.AiConversations.CountAsync()).ShouldBe(0, "nothing may be written for an anonymous caller");
    }

    [Fact]
    public async Task Handle_Should_Reject_AutoApprove_Without_Approval_Permission()
    {
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(_userId);
        _userService.HasPermissionAsync(_userId.ToString(), FSH.Modules.Ai.Contracts.Authorization.AiPermissions.Ai.Approve, Arg.Any<CancellationToken>())
            .Returns(false);

        ForbiddenException ex = await Should.ThrowAsync<ForbiddenException>(() =>
            CreateHandler(db).Handle(
                new CreateAiConversationCommand("t", ApprovalMode: AiApprovalMode.AutoApprove),
                CancellationToken.None).AsTask());

        ex.MessageKey.ShouldBe("Ai.ApprovalModeForbidden");
        (await db.AiConversations.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Handle_Should_Allow_AutoApprove_With_Approval_Permission()
    {
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(_userId);
        _userService.HasPermissionAsync(_userId.ToString(), FSH.Modules.Ai.Contracts.Authorization.AiPermissions.Ai.Approve, Arg.Any<CancellationToken>())
            .Returns(true);

        Guid id = await CreateHandler(db).Handle(
            new CreateAiConversationCommand("t", ApprovalMode: AiApprovalMode.AutoApprove),
            CancellationToken.None);

        AiConversation? stored = await db.AiConversations.AsNoTracking().SingleAsync(c => c.Id == id);
        stored.ApprovalMode.ShouldBe(AiApprovalMode.AutoApprove);
    }

    [Fact]
    public async Task Handle_Should_Stamp_The_Ambient_Tenant_On_Save()
    {
        // Arrange — proves tenant isolation is actually live on this context, not merely configured:
        // the handler never touches TenantId, BaseDbContext does.
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantA);
        _currentUser.GetUserId().Returns(_userId);

        // Act
        Guid id = await CreateHandler(db).Handle(new CreateAiConversationCommand("t"), CancellationToken.None);

        // Assert
        string? tenantId = await db.AiConversations
            .IgnoreQueryFilters()
            .Where(c => c.Id == id)
            .Select(c => EF.Property<string>(c, "TenantId"))
            .FirstOrDefaultAsync();
        tenantId.ShouldBe(AiTestHarness.TenantA);
    }

    [Fact]
    public async Task Handle_Should_Pin_The_Supplied_ModelId()
    {
        // Arrange — the handler writes the pin; the validator (tested separately) gates unknown ids.
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(_userId);

        // Act
        Guid id = await CreateHandler(db).Handle(
            new CreateAiConversationCommand("t", "gpt-4o-mini"), CancellationToken.None);

        // Assert
        AiConversation? stored = await db.AiConversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        stored.ShouldNotBeNull();
        stored.ModelId.ShouldBe("gpt-4o-mini");
    }

    [Fact]
    public async Task Handle_Should_Leave_ModelId_Null_When_None_Is_Supplied()
    {
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(_userId);

        Guid id = await CreateHandler(db).Handle(new CreateAiConversationCommand("t"), CancellationToken.None);

        AiConversation? stored = await db.AiConversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        stored.ShouldNotBeNull();
        stored.ModelId.ShouldBeNull("an unpinned conversation resolves the default model at send time");
    }
}
