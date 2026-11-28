using Ai.Tests.Support;
using FSH.Framework.Core.Domain;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.Extensions;
using FSH.Modules.Ai.Services.Agent.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Features.AiExtensions;

public sealed class AiExtensionServiceTests
{
    private const string WordId = "word";

    private readonly AiTestHarness _harness = new();

    [Fact]
    public async Task SetEnabledAsync_Should_Persist_Disable_And_Reenable_States_Visible_To_List()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        AiExtensionCatalog catalog = CreateCatalog();
        AiExtensionService service = CreateService(db, catalog);
        AiExtensionDto initiallyEnabled = (await service.ListAsync(CancellationToken.None))
            .Single(x => x.Id == WordId);
        DateTime firstUpdate = DateTime.UtcNow;

        // Act
        AiExtensionDto disabled = await service.SetEnabledAsync(WordId, false, CancellationToken.None);
        AiExtensionState stored = await db.AiExtensionStates.AsNoTracking()
            .SingleAsync(x => x.ExtensionId == WordId);
        await using AiDbContext reader = _harness.CreateContext();
        AiExtensionService readerService = CreateService(reader, catalog);
        AiExtensionDto listedDisabled = (await readerService.ListAsync(CancellationToken.None))
            .Single(x => x.Id == WordId);
        AiExtensionDto enabled = await readerService.SetEnabledAsync(WordId, true, CancellationToken.None);
        AiExtensionDto listedEnabled = (await readerService.ListAsync(CancellationToken.None))
            .Single(x => x.Id == WordId);

        // Assert
        initiallyEnabled.Enabled.ShouldBeTrue();
        initiallyEnabled.BuiltIn.ShouldBeTrue();
        initiallyEnabled.Fingerprint.ShouldNotBeNullOrWhiteSpace();
        initiallyEnabled.UpdatedAtUtc.ShouldBeNull();
        disabled.Enabled.ShouldBeFalse();
        stored.Enabled.ShouldBeFalse();
        stored.UpdatedAtUtc.ShouldBeGreaterThanOrEqualTo(firstUpdate);
        listedDisabled.Enabled.ShouldBeFalse();
        listedDisabled.UpdatedAtUtc.ShouldBe(stored.UpdatedAtUtc);
        enabled.Enabled.ShouldBeTrue();
        listedEnabled.Enabled.ShouldBeTrue();
        (await reader.AiExtensionStates.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task SetEnabledAsync_Should_Throw_NotFound_When_The_Extension_Is_Unknown()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        AiExtensionService service = CreateService(db, CreateCatalog());

        // Act
        NotFoundException exception = await Should.ThrowAsync<NotFoundException>(async () =>
            await service.SetEnabledAsync("missing-pack", true, CancellationToken.None));

        // Assert
        exception.Message.ShouldContain("missing-pack");
        (await db.AiExtensionStates.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task AiExtensionState_Should_Be_Global_And_Readable_Across_Tenants()
    {
        // Arrange
        DateTime now = DateTime.UtcNow;
        await using AiDbContext tenantA = _harness.CreateContext(AiTestHarness.TenantA);
        tenantA.AiExtensionStates.Add(AiExtensionState.Create(WordId, false, now));
        await tenantA.SaveChangesAsync(CancellationToken.None);
        await using AiDbContext tenantB = _harness.CreateContext(AiTestHarness.TenantB);

        // Act
        AiExtensionState? state = await tenantB.AiExtensionStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ExtensionId == WordId);

        // Assert
        typeof(IGlobalEntity).IsAssignableFrom(typeof(AiExtensionState)).ShouldBeTrue();
        state.ShouldNotBeNull();
        state.Enabled.ShouldBeFalse();
        state.UpdatedAtUtc.ShouldBe(now);
    }

    [Fact]
    public async Task AiExtensionState_Should_Use_Update_Timestamp_As_Concurrency_Token()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();

        // Act
        IProperty property = db.Model.FindEntityType(typeof(AiExtensionState))!
            .FindProperty(nameof(AiExtensionState.UpdatedAtUtc))!;

        // Assert
        property.IsConcurrencyToken.ShouldBeTrue();
    }

    private static AiExtensionCatalog CreateCatalog() =>
        new(Options.Create(new AiOptions()), NullLogger<AiExtensionCatalog>.Instance);

    private static AiExtensionService CreateService(AiDbContext db, AiExtensionCatalog catalog) =>
        new(db, catalog, TimeProvider.System);
}
