using Ai.Tests.Support;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiPlatformUsage;

namespace Ai.Tests.Features;

/// <summary>
/// The operator view must aggregate every tenant's ledger (IgnoreQueryFilters), not just the ambient
/// tenant's. Seeding through two tenant contexts and reading through one proves the filter is dropped.
/// </summary>
public sealed class GetAiPlatformUsageQueryHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid User = Guid.CreateVersion7();

    private readonly AiTestHarness _harness = new();
    private readonly FixedTimeProvider _clock = new(Now);

    private static DateTime DaysAgo(int days) => Now.UtcDateTime.AddDays(-days);

    private async Task SeedAsync(string tenantId, params (string Model, int In, int Out, int Cached, DateTime At)[] rows)
    {
        await using AiDbContext db = _harness.CreateContext(tenantId);
        foreach ((string model, int input, int output, int cached, DateTime at) in rows)
        {
            db.AiTokenUsages.Add(AiTokenUsage.Record(User, null, model, input, output, cached, at));
        }

        await db.SaveChangesAsync();
    }

    private GetAiPlatformUsageQueryHandler CreateHandler(AiDbContext db) => new(db, _clock);

    [Fact]
    public async Task Handle_Should_Aggregate_Across_All_Tenants()
    {
        // Arrange — rows live in two tenants; the operator report must sum both.
        await SeedAsync(AiTestHarness.TenantA, ("deepseek-chat", 100, 10, 5, DaysAgo(1)));
        await SeedAsync(AiTestHarness.TenantB, ("deepseek-chat", 50, 5, 0, DaysAgo(2)));
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantA);

        // Act
        AiPlatformUsageDto usage = await CreateHandler(db)
            .Handle(new GetAiPlatformUsageQuery(DaysAgo(10), Now.UtcDateTime), CancellationToken.None);

        // Assert
        usage.TotalInputTokens.ShouldBe(150);
        usage.TotalOutputTokens.ShouldBe(15);
        usage.TotalCachedReadTokens.ShouldBe(5);
        AiUsageByModelDto model = usage.ByModel.ShouldHaveSingleItem();
        model.Model.ShouldBe("deepseek-chat");
        model.CallCount.ShouldBe(2);
    }

    [Fact]
    public async Task Handle_Should_Group_By_Model_And_By_Day()
    {
        await SeedAsync(AiTestHarness.TenantA,
            ("model-a", 10, 1, 0, DaysAgo(1)),
            ("model-b", 20, 2, 0, DaysAgo(1)),
            ("model-a", 30, 3, 0, DaysAgo(2)));
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantA);

        AiPlatformUsageDto usage = await CreateHandler(db)
            .Handle(new GetAiPlatformUsageQuery(DaysAgo(10), Now.UtcDateTime), CancellationToken.None);

        usage.ByModel.Select(m => m.Model).ShouldBe(new[] { "model-a", "model-b" });
        usage.ByModel.Single(m => m.Model == "model-a").InputTokens.ShouldBe(40);
        usage.ByDay.Count.ShouldBe(2);
        usage.ByDay.First().Date.ShouldBe(DaysAgo(2).Date, "days are ordered oldest first");
        usage.ByDay.Sum(d => d.InputTokens).ShouldBe(60);
    }

    [Fact]
    public async Task Handle_Should_Default_To_The_Last_30_Days()
    {
        await SeedAsync(AiTestHarness.TenantA,
            ("m", 10, 1, 0, DaysAgo(1)),
            ("m", 999, 999, 0, DaysAgo(40)));
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantA);

        AiPlatformUsageDto usage = await CreateHandler(db).Handle(new GetAiPlatformUsageQuery(), CancellationToken.None);

        usage.ToUtc.ShouldBe(Now.UtcDateTime);
        usage.FromUtc.ShouldBe(Now.UtcDateTime.AddDays(-GetAiPlatformUsageQueryHandler.DefaultWindowDays));
        usage.TotalInputTokens.ShouldBe(10, "the 40-day-old row falls outside the default window");
    }

    [Fact]
    public async Task Handle_Should_Report_Zeroes_When_The_Ledger_Is_Empty()
    {
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantA);

        AiPlatformUsageDto usage = await CreateHandler(db).Handle(new GetAiPlatformUsageQuery(), CancellationToken.None);

        usage.ByModel.ShouldBeEmpty();
        usage.ByDay.ShouldBeEmpty();
        usage.TotalInputTokens.ShouldBe(0);
    }
}