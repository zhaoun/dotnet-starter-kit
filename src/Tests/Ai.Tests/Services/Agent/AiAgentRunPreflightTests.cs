using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Agent;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services.Agent;

public sealed class AiAgentRunPreflightTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly Guid _userId = Guid.CreateVersion7();

    public AiAgentRunPreflightTests()
    {
        _currentUser.GetUserId().Returns(_userId);
        _currentUser.GetTenant().Returns(AiTestHarness.TenantA);
        _userService.HasPermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
    }

    [Fact]
    public async Task RunAsync_Should_Publish_The_Conversation_Id_On_Success()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext context = new();

        AiConversation conversation = await Create(db, context).RunAsync(id, false, CancellationToken.None);

        conversation.Id.ShouldBe(id);
        context.ConversationId.ShouldBe(id);
    }

    [Fact]
    public async Task RunAsync_Should_Throw_Unauthorized_When_The_Caller_Is_Anonymous()
    {
        await using AiDbContext db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(Guid.Empty);

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await Create(db, new AiAgentSessionContext()).RunAsync(Guid.CreateVersion7(), false, CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Unauthorized);
        ex.MessageKey.ShouldBe("Ai.CreatorRequired");
    }

    [Fact]
    public async Task RunAsync_Should_Throw_NotFound_For_Another_Users_Conversation()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db, Guid.CreateVersion7());

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await Create(db, new AiAgentSessionContext()).RunAsync(id, false, CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RunAsync_Should_Throw_Conflict_When_The_Conversation_Is_Archived()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db, status: AiConversationStatus.Archived);

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await Create(db, new AiAgentSessionContext()).RunAsync(id, false, CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Conflict);
        ex.MessageKey.ShouldBe("Ai.ConversationArchived");
    }

    [Fact]
    public async Task RunAsync_Should_Throw_TooManyRequests_When_The_Rolling_Budget_Is_Exhausted()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        db.AiTokenUsages.Add(AiTokenUsage.Record(_userId, id, "test-model", 600, 500, 0));
        await db.SaveChangesAsync();

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await Create(db, new AiAgentSessionContext(), tokenBudget: 1000).RunAsync(id, false, CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.TooManyRequests);
        ex.MessageKey.ShouldBe("Ai.UsageBudgetExceeded");
    }

    [Fact]
    public async Task RunAsync_Should_Throw_Forbidden_When_Resolving_An_Approval_Without_The_Permission()
    {
        // AG-UI carries send and approve through one endpoint, so the gate is here, not on a route.
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        _userService.HasPermissionAsync(_userId.ToString(), AiPermissions.Ai.Approve, Arg.Any<CancellationToken>())
            .Returns(false);

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await Create(db, new AiAgentSessionContext()).RunAsync(id, true, CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
        ex.MessageKey.ShouldBe("Ai.ApproveForbidden");
    }

    [Fact]
    public async Task RunAsync_Should_Not_Require_The_Approve_Permission_For_A_Plain_Message()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        _userService.HasPermissionAsync(Arg.Any<string>(), AiPermissions.Ai.Approve, Arg.Any<CancellationToken>())
            .Returns(false);

        AiConversation conversation = await Create(db, new AiAgentSessionContext()).RunAsync(id, false, CancellationToken.None);

        conversation.Id.ShouldBe(id);
    }

    private AiAgentRunPreflight Create(AiDbContext db, AiAgentSessionContext context, long tokenBudget = 1_000_000) =>
        new(db, _currentUser, Options.Create(new AiOptions { PerUserTokenBudget24h = tokenBudget }), _userService, context);

    private async Task<Guid> SeedAsync(
        AiDbContext db,
        Guid? ownerId = null,
        AiConversationStatus status = AiConversationStatus.Active)
    {
        var conversation = AiConversation.Create("t", ownerId ?? _userId);
        if (status != AiConversationStatus.Active)
        {
            conversation.SetStatus(status);
        }

        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return conversation.Id;
    }
}