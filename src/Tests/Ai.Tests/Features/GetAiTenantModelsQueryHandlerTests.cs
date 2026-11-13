using Ai.Tests.Support;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiTenantModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Features;

/// <summary>
/// The operator read side: no saved row means the tenant inherits the whole catalog; a saved row
/// returns its selection; the catalog always lists every platform model with its configured flag.
/// </summary>
public sealed class GetAiTenantModelsQueryHandlerTests
{
    private readonly AiTestHarness _harness = new();

    private static AiOptions Catalog() => new()
    {
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://provider.test/v1", ApiKey = "sk-test" },
            ["empty"] = new AiProviderOptions(),
        },
        Models =
        {
            ["model-a"] = new AiModelOptions { Provider = "openai", Model = "vendor-a", DisplayName = "Model A" },
            ["model-b"] = new AiModelOptions { Provider = "empty", Model = "vendor-b" },
        },
    };

    private static GetAiTenantModelsQueryHandler CreateHandler(AiDbContext db) =>
        new(db, Options.Create(Catalog()));

    [Fact]
    public async Task Handle_Should_Return_The_Full_Catalog_As_Inherited_When_No_Row_Exists()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiTenantModelsDto dto = await CreateHandler(db).Handle(new GetAiTenantModelsQuery(), CancellationToken.None);

        dto.IsInherited.ShouldBeTrue();
        dto.AllowedModels.ShouldBe(new[] { "model-a", "model-b" }, ignoreOrder: true);
        dto.DefaultModel.ShouldBeNull();
        dto.Catalog.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Handle_Should_Return_The_Saved_Selection_And_Default()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a"], "model-a"));
        await db.SaveChangesAsync();

        AiTenantModelsDto dto = await CreateHandler(db).Handle(new GetAiTenantModelsQuery(), CancellationToken.None);

        dto.IsInherited.ShouldBeFalse();
        dto.AllowedModels.ShouldBe(new[] { "model-a" });
        dto.DefaultModel.ShouldBe("model-a");
    }

    [Fact]
    public async Task Handle_Should_Mark_Unconfigured_Models_In_The_Catalog()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiTenantModelsDto dto = await CreateHandler(db).Handle(new GetAiTenantModelsQuery(), CancellationToken.None);

        dto.Catalog.Single(m => m.Id == "model-a").IsConfigured.ShouldBeTrue();
        dto.Catalog.Single(m => m.Id == "model-b").IsConfigured.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_Not_See_Another_Tenants_Row()
    {
        await using AiDbContext dbA = _harness.CreateContext(AiTestHarness.TenantA);
        dbA.AiTenantModelSettings.Add(AiTenantModelSettings.Create([], null));
        await dbA.SaveChangesAsync();

        await using AiDbContext dbB = _harness.CreateContext(AiTestHarness.TenantB);
        AiTenantModelsDto dto = await CreateHandler(dbB).Handle(new GetAiTenantModelsQuery(), CancellationToken.None);

        dto.IsInherited.ShouldBeTrue("tenant B has no row of its own");
        dto.AllowedModels.Count.ShouldBe(2);
    }
}