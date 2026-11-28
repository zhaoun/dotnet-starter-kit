using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.ListAiConversations;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

using FSH.Modules.Ai;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Features;

/// <summary>
/// Search is deliberately not covered here: the handler uses <c>EF.Functions.ILike</c>, which is
/// Npgsql-specific and the InMemory provider cannot translate it. Paging, clamping, filtering and
/// sorting are provider-independent and are covered; the search branch needs a real database.
/// </summary>
public sealed class ListAiConversationsQueryHandlerTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly Guid _userId = Guid.CreateVersion7();

    private static readonly IOptions<AiOptions> Settings = Options.Create(new AiOptions());

    public ListAiConversationsQueryHandlerTests()
    {
        _currentUser.GetUserId().Returns(_userId);
    }

    private async Task SeedAsync(AiDbContext db, params string[] titles)
    {
        foreach (string title in titles)
        {
            db.AiConversations.Add(AiConversation.Create(title, _userId));
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Handle_Should_Page_And_Report_Totals()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db, "c1", "c2", "c3", "c4", "c5");
        var handler = new ListAiConversationsQueryHandler(db, Settings, _currentUser);
        var query = new ListAiConversationsQuery { PageNumber = 1, PageSize = 2, SortBy = "TITLE", SortDir = "asc" };

        // Act
        PagedResponse<AiConversationDto> page = await handler.Handle(query, CancellationToken.None);

        // Assert
        page.Items.Select(i => i.Title).ShouldBe(new[] { "c1", "c2" });
        page.TotalCount.ShouldBe(5);
        page.PageNumber.ShouldBe(1);
        page.PageSize.ShouldBe(2);
        page.TotalPages.ShouldBe(3);
        page.HasNext.ShouldBeTrue();
        page.HasPrevious.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_Advance_To_The_Next_Page()
    {
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db, "c1", "c2", "c3", "c4", "c5");
        var handler = new ListAiConversationsQueryHandler(db, Settings, _currentUser);

        PagedResponse<AiConversationDto> page = await handler.Handle(
            new ListAiConversationsQuery { PageNumber = 3, PageSize = 2, SortBy = "TITLE", SortDir = "asc" },
            CancellationToken.None);

        page.Items.Select(i => i.Title).ShouldBe(new[] { "c5" }, "the last page is short, not empty");
        page.HasNext.ShouldBeFalse();
        page.HasPrevious.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0, 0, 1, 20)]
    [InlineData(-1, -5, 1, 20)]
    [InlineData(1, 5000, 1, 20)]
    public async Task Handle_Should_Clamp_An_Out_Of_Range_Page_Request(
        int requestedPage, int requestedSize, int expectedPage, int expectedSize)
    {
        // The validator rejects these too; the clamp is the second line of defence for a caller that
        // reaches the handler directly.
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db, "c1");

        PagedResponse<AiConversationDto> page = await new ListAiConversationsQueryHandler(db, Settings, _currentUser).Handle(
            new ListAiConversationsQuery { PageNumber = requestedPage, PageSize = requestedSize },
            CancellationToken.None);

        page.PageNumber.ShouldBe(expectedPage);
        page.PageSize.ShouldBe(expectedSize);
    }

    [Fact]
    public async Task Handle_Should_Filter_By_Status()
    {
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db, "c1", "c2");
        var handler = new ListAiConversationsQueryHandler(db, Settings, _currentUser);

        (await handler.Handle(
            new ListAiConversationsQuery { Status = AiConversationStatus.Active }, CancellationToken.None))
            .TotalCount.ShouldBe(2);

        (await handler.Handle(
            new ListAiConversationsQuery { Status = AiConversationStatus.Archived }, CancellationToken.None))
            .TotalCount.ShouldBe(0, "nothing can be archived yet, and the filter must not silently pass everything");
    }

    [Fact]
    public async Task Handle_Should_Sort_By_Title_Descending_When_Requested()
    {
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db, "alpha", "bravo", "charlie");

        PagedResponse<AiConversationDto> page = await new ListAiConversationsQueryHandler(db, Settings, _currentUser).Handle(
            new ListAiConversationsQuery { SortBy = "TITLE", SortDir = "desc" }, CancellationToken.None);

        page.Items.Select(i => i.Title).ShouldBe(new[] { "charlie", "bravo", "alpha" });
    }

    [Fact]
    public async Task Handle_Should_Default_To_Newest_First()
    {
        await using AiDbContext db = _harness.CreateContext();
        var older = AiConversation.Create("older", _userId);
        db.AiConversations.Add(older);
        await db.SaveChangesAsync();
        var newer = AiConversation.Create("newer", _userId);
        db.AiConversations.Add(newer);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        PagedResponse<AiConversationDto> page = await new ListAiConversationsQueryHandler(db, Settings, _currentUser)
            .Handle(new ListAiConversationsQuery(), CancellationToken.None);

        page.Items.First().Id.ShouldBe(newer.Id);
    }

    [Fact]
    public async Task Handle_Should_Report_Each_Conversations_Message_Count()
    {
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db, "with-messages", "empty");
        Guid withMessages = await db.AiConversations
            .Where(c => c.Title == "with-messages").Select(c => c.Id).SingleAsync();
        db.AiMessages.Add(AiMessage.Create(withMessages, AiMessageRole.User, "a", 0, 0));
        db.AiMessages.Add(AiMessage.Create(withMessages, AiMessageRole.Assistant, "b", 0, 0));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        PagedResponse<AiConversationDto> page = await new ListAiConversationsQueryHandler(db, Settings, _currentUser).Handle(
            new ListAiConversationsQuery { SortBy = "TITLE", SortDir = "asc" }, CancellationToken.None);

        page.Items.First(i => i.Title == "with-messages").MessageCount.ShouldBe(2);
        page.Items.First(i => i.Title == "empty").MessageCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_Should_Not_Return_Another_Tenants_Conversations()
    {
        // Arrange — Finbuckle binds the tenant at context construction, so reading as another tenant
        // means a second context over the same in-memory database.
        await using (AiDbContext writer = _harness.CreateContext(AiTestHarness.TenantA))
        {
            await SeedAsync(writer, "c1", "c2");
        }

        // Act
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantB);
        PagedResponse<AiConversationDto> page = await new ListAiConversationsQueryHandler(db, Settings, _currentUser)
            .Handle(new ListAiConversationsQuery(), CancellationToken.None);

        // Assert
        page.TotalCount.ShouldBe(0);
        page.Items.ShouldBeEmpty();
        (await db.AiConversations.IgnoreQueryFilters().CountAsync())
            .ShouldBe(2, "the rows are there; the tenant filter is what hides them");
    }

    [Fact]
    public async Task Handle_Should_Not_Return_Another_Users_Conversations()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiConversations.Add(AiConversation.Create("mine", _userId));
        db.AiConversations.Add(AiConversation.Create("someone else", Guid.CreateVersion7()));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        PagedResponse<AiConversationDto> page = await new ListAiConversationsQueryHandler(db, Settings, _currentUser)
            .Handle(new ListAiConversationsQuery(), CancellationToken.None);

        page.Items.Select(i => i.Title).ShouldBe(["mine"]);
        page.TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_Should_Return_An_Empty_Page_When_The_Tenant_Has_Nothing()
    {
        await using AiDbContext db = _harness.CreateContext();

        PagedResponse<AiConversationDto> page = await new ListAiConversationsQueryHandler(db, Settings, _currentUser)
            .Handle(new ListAiConversationsQuery(), CancellationToken.None);

        page.Items.ShouldBeEmpty();
        page.TotalCount.ShouldBe(0);
        page.TotalPages.ShouldBe(0);
        page.HasNext.ShouldBeFalse();
    }
}
