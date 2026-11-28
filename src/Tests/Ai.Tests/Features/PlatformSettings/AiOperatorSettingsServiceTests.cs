using System.Globalization;
using Ai.Tests.Support;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Platform.Data;
using FSH.Modules.Ai.Platform.Domain;
using FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace Ai.Tests.Features.PlatformSettings;

public sealed class AiOperatorSettingsServiceTests
{
    private readonly DateTime _now = new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task GetAsync_Should_Use_The_Configured_Default_When_No_Override_Exists()
    {
        await using AiPlatformDbContext db = CreateDb();
        AiOperatorSettingsService service = CreateService(db, configuredDefault: 12);

        AiOperatorSettingsDto result = await service.GetAsync(CancellationToken.None);

        result.MaxIterations.ShouldBe(12);
        result.ConfiguredDefault.ShouldBe(12);
        result.IsDatabaseOverride.ShouldBeFalse();
        result.MinimumIterations.ShouldBe(1);
        result.MaximumIterations.ShouldBe(50);
    }

    [Fact]
    public async Task SetAsync_Should_Persist_An_Override_Used_By_The_Runtime_Provider()
    {
        await using AiPlatformDbContext db = CreateDb();
        AiOperatorSettingsService service = CreateService(db, configuredDefault: 8);

        AiOperatorSettingsDto saved = await service.SetAsync(24, CancellationToken.None);
        int effective = await service.GetMaxIterationsAsync(CancellationToken.None);

        saved.MaxIterations.ShouldBe(24);
        saved.IsDatabaseOverride.ShouldBeTrue();
        saved.UpdatedAtUtc.ShouldBe(_now);
        effective.ShouldBe(24);
        (await db.Settings.SingleAsync()).Value.ShouldBe("24");
    }

    [Fact]
    public async Task SetAsync_Should_Restore_The_Configured_Default_When_Value_Is_Null()
    {
        await using AiPlatformDbContext db = CreateDb();
        AiOperatorSettingsService service = CreateService(db, configuredDefault: 15);
        await service.SetAsync(30, CancellationToken.None);

        AiOperatorSettingsDto reset = await service.SetAsync(null, CancellationToken.None);

        reset.MaxIterations.ShouldBe(15);
        reset.IsDatabaseOverride.ShouldBeFalse();
        reset.UpdatedAtUtc.ShouldBeNull();
        (await db.Settings.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task GetMaxIterationsAsync_Should_Ignore_An_Invalid_Persisted_Value()
    {
        await using AiPlatformDbContext db = CreateDb();
        db.Settings.Add(AiPlatformSetting.Create(AiOperatorSettingsService.MaxIterationsKey, "999", _now));
        await db.SaveChangesAsync();
        AiOperatorSettingsService service = CreateService(db, configuredDefault: 9);

        int effective = await service.GetMaxIterationsAsync(CancellationToken.None);

        effective.ShouldBe(9);
    }

    private static AiPlatformDbContext CreateDb()
    {
        DbContextOptionsBuilder<AiPlatformDbContext> builder = new();
        builder.UseInMemoryDatabase($"ai-platform-settings-{Guid.NewGuid():N}");
        return new AiPlatformDbContext(builder.Options);
    }

    private static AiOperatorSettingsService CreateService(AiPlatformDbContext db, int configuredDefault)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:MaxIterations"] = configuredDefault.ToString(CultureInfo.InvariantCulture),
            })
            .Build();
        return new AiOperatorSettingsService(
            db,
            configuration,
            new FixedTimeProvider(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero)),
            NullLogger<AiOperatorSettingsService>.Instance);
    }
}
