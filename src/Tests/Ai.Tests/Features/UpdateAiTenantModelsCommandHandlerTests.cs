using Ai.Tests.Support;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiTenantModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Features;

/// <summary>
/// The tenant access row is a singleton per tenant: the first write creates it, every later write
/// updates the same row, and the ambient tenant is stamped by BaseDbContext, not the handler.
/// </summary>
public sealed class UpdateAiTenantModelsCommandHandlerTests
{
    private readonly AiTestHarness _harness = new();

    private static AiOptions Catalog() => new()
    {
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://provider.test/v1", ApiKey = "sk-test" },
        },
        Models =
        {
            ["model-a"] = new AiModelOptions { Provider = "openai", Model = "vendor-a" },
            ["model-b"] = new AiModelOptions { Provider = "openai", Model = "vendor-b" },
        },
    };

    private static UpdateAiTenantModelsCommandHandler CreateHandler(AiDbContext db) =>
        new(db, Options.Create(Catalog()));

    [Fact]
    public async Task Handle_Should_Create_The_Row_On_First_Write()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiTenantModelsDto dto = await CreateHandler(db).Handle(
            new UpdateAiTenantModelsCommand(["model-a"], "model-a"), CancellationToken.None);

        dto.IsInherited.ShouldBeFalse();
        dto.AllowedModels.ShouldBe(new[] { "model-a" });
        dto.DefaultModel.ShouldBe("model-a");
        (await db.AiTenantModelSettings.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Handle_Should_Update_The_Same_Row_On_Later_Writes()
    {
        await using AiDbContext db = _harness.CreateContext();
        var handler = CreateHandler(db);
        await handler.Handle(new UpdateAiTenantModelsCommand(["model-a"], "model-a"), CancellationToken.None);

        AiTenantModelsDto dto = await handler.Handle(
            new UpdateAiTenantModelsCommand(["model-b"], null), CancellationToken.None);

        (await db.AiTenantModelSettings.CountAsync()).ShouldBe(1, "upsert must not accumulate rows");
        dto.AllowedModels.ShouldBe(new[] { "model-b" });
        dto.DefaultModel.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_Should_Persist_An_Empty_List_As_Disabled()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiTenantModelsDto dto = await CreateHandler(db).Handle(
            new UpdateAiTenantModelsCommand([], null), CancellationToken.None);

        dto.IsInherited.ShouldBeFalse();
        dto.AllowedModels.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_Should_Stamp_The_Ambient_Tenant()
    {
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantA);

        await CreateHandler(db).Handle(new UpdateAiTenantModelsCommand(["model-a"], null), CancellationToken.None);

        string? tenantId = await db.AiTenantModelSettings
            .IgnoreQueryFilters()
            .Select(row => EF.Property<string>(row, "TenantId"))
            .SingleAsync();
        tenantId.ShouldBe(AiTestHarness.TenantA);
    }
}