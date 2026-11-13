using Ai.Tests.Support;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiUsage;
using Microsoft.EntityFrameworkCore;

namespace Ai.Tests.Features;

public sealed class GetAiUsageQueryHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid User = Guid.CreateVersion7();

    private readonly AiTestHarness _harness = new();
    private readonly FixedTimeProvider _clock = new(Now);

    private static DateTime DaysAgo(int days) => Now.UtcDateTime.AddDays(-days);

    private static async Task SeedAsync(
        AiDbContext db,
        params (string Model, int In, int Out, int Cached, DateTime At)[] rows)
    {
        foreach ((string model, int input, int output, int cached, DateTime at) in rows)
        {
            db.AiTokenUsages.Add(AiTokenUsage.Record(User, null, model, input, output, cached, at));
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private GetAiUsageQueryHandler CreateHandler(AiDbContext db) => new(db, _clock);

    [Fact]
    public async Task Handle_Should_Aggregate_By_Model_Within_The_Window()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db,
            ("model-a", 100, 10, 5, DaysAgo(1)),
            ("model-a", 50, 5, 0, DaysAgo(2)),
            ("model-b", 7, 3, 1, DaysAgo(3)));
        var query = new GetAiUsageQuery(DaysAgo(10), Now.UtcDateTime);

        // Act
        AiUsageDto usage = await CreateHandler(db).Handle(query, CancellationToken.None);

        // Assert
        usage.ByModel.Count.ShouldBe(2);
        AiUsageByModelDto a = usage.ByModel.Single(m => m.Model == "model-a");
        a.InputTokens.ShouldBe(150);
        a.OutputTokens.ShouldBe(15);
        a.CachedReadTokens.ShouldBe(5);
        a.CallCount.ShouldBe(2);
        usage.ByModel.Single(m => m.Model == "model-b").CallCount.ShouldBe(1);
        usage.TotalInputTokens.ShouldBe(157);
        usage.TotalOutputTokens.ShouldBe(18);
        usage.TotalCachedReadTokens.ShouldBe(6);
        usage.FromUtc.ShouldBe(DaysAgo(10));
        usage.ToUtc.ShouldBe(Now.UtcDateTime);
    }

    [Fact]
    public async Task Handle_Should_Order_Models_Deterministically()
    {
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db,
            ("zeta", 1, 1, 0, DaysAgo(1)),
            ("alpha", 1, 1, 0, DaysAgo(1)),
            ("mid", 1, 1, 0, DaysAgo(1)));

        AiUsageDto usage = await CreateHandler(db).Handle(new GetAiUsageQuery(), CancellationToken.None);

        usage.ByModel.Select(m => m.Model).ShouldBe(new[] { "alpha", "mid", "zeta" },
            "an unordered ledger makes the response order depend on the database's grouping");
    }

    [Fact]
    public async Task Handle_Should_Default_To_The_Last_30_Days_When_No_Window_Is_Given()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db,
            ("model-a", 10, 1, 0, DaysAgo(1)),
            ("model-a", 999, 999, 999, DaysAgo(40)));

        // Act
        AiUsageDto usage = await CreateHandler(db).Handle(new GetAiUsageQuery(), CancellationToken.None);

        // Assert
        usage.ToUtc.ShouldBe(Now.UtcDateTime, "the upper bound comes from the injected clock, not DateTime.UtcNow");
        usage.FromUtc.ShouldBe(Now.UtcDateTime.AddDays(-GetAiUsageQueryHandler.DefaultWindowDays));
        usage.TotalInputTokens.ShouldBe(10, "the 40-day-old row falls outside the default window");
        usage.ByModel.Single().CallCount.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_Should_Exclude_Rows_Outside_An_Explicit_Window()
    {
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db,
            ("model-a", 10, 1, 0, DaysAgo(5)),
            ("model-a", 20, 2, 0, DaysAgo(1)));

        AiUsageDto usage = await CreateHandler(db).Handle(
            new GetAiUsageQuery(DaysAgo(10), DaysAgo(3)), CancellationToken.None);

        usage.TotalInputTokens.ShouldBe(10, "the row from a day ago is outside the requested window");
        usage.ByModel.Single().CallCount.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_Should_Report_Zeroes_When_The_Ledger_Is_Empty()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiUsageDto usage = await CreateHandler(db).Handle(new GetAiUsageQuery(), CancellationToken.None);

        usage.ByModel.ShouldBeEmpty();
        usage.TotalInputTokens.ShouldBe(0);
        usage.TotalOutputTokens.ShouldBe(0);
        usage.TotalCachedReadTokens.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_Should_See_Only_The_Current_Tenants_Ledger()
    {
        // Arrange — the ledger is tenant-scoped accounting, so one tenant must never read another's
        // spend. Finbuckle binds the tenant at context construction, so this needs a second context.
        await using (AiDbContext writer = _harness.CreateContext(AiTestHarness.TenantA))
        {
            await SeedAsync(writer, ("model-a", 100, 10, 0, DaysAgo(1)));
        }

        // Act
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantB);
        AiUsageDto usage = await CreateHandler(db).Handle(new GetAiUsageQuery(), CancellationToken.None);

        // Assert
        usage.TotalInputTokens.ShouldBe(0);
        usage.ByModel.ShouldBeEmpty();
        (await db.AiTokenUsages.IgnoreQueryFilters().CountAsync())
            .ShouldBe(1, "the row exists; the tenant filter is what hides it");
    }

    [Fact]
    public async Task Handle_Should_Sum_Across_Calls_Without_Overflowing_An_Int()
    {
        // Two rows just under int.MaxValue each: an int accumulator would wrap and report a negative spend.
        await using AiDbContext db = _harness.CreateContext();
        await SeedAsync(db,
            ("model-a", 1_500_000_000, 0, 0, DaysAgo(1)),
            ("model-a", 1_500_000_000, 0, 0, DaysAgo(2)));

        AiUsageDto usage = await CreateHandler(db).Handle(new GetAiUsageQuery(), CancellationToken.None);

        usage.TotalInputTokens.ShouldBe(3_000_000_000L);
        usage.ByModel.Single().InputTokens.ShouldBe(3_000_000_000L);
    }
}
