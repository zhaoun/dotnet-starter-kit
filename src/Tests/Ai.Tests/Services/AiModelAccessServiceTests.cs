using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services;

/// <summary>
/// The access resolver is the one place the catalog, the create/send paths and the validators share,
/// so its semantics are pinned here: missing row inherits, empty list denies, the effective set is
/// the three-level intersection, and the default chain skips candidates the user may not use.
/// </summary>
public sealed class AiModelAccessServiceTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly Guid _userId = Guid.CreateVersion7();

    private static AiOptions Catalog() => new()
    {
        DefaultModel = "model-a",
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://provider.test/v1", ApiKey = "sk-test" },
            ["empty"] = new AiProviderOptions(),
        },
        Models =
        {
            ["model-a"] = new AiModelOptions { Provider = "openai", Model = "vendor-a" },
            ["model-b"] = new AiModelOptions { Provider = "openai", Model = "vendor-b" },
            ["model-c"] = new AiModelOptions { Provider = "empty", Model = "vendor-c" },
        },
    };

    private AiModelAccessService CreateService(AiDbContext db, AiOptions? options = null)
    {
        _currentUser.GetUserId().Returns(_userId);
        _currentUser.GetTenant().Returns(AiTestHarness.TenantA);
        return new AiModelAccessService(db, _currentUser, Options.Create(options ?? Catalog()));
    }

    [Fact]
    public async Task No_Rows_Should_Inherit_Every_Catalog_Model()
    {
        await using AiDbContext db = _harness.CreateContext();
        AiModelAccessService service = CreateService(db);

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.AllowedModelIds.ShouldBe(new[] { "model-a", "model-b", "model-c" }, ignoreOrder: true);
        access.DefaultModelId.ShouldBe("model-a");
    }

    [Fact]
    public async Task An_Empty_Tenant_List_Should_Deny_Everything()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create([], null));
        await db.SaveChangesAsync();
        AiModelAccessService service = CreateService(db);

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.AllowedModelIds.ShouldBeEmpty();
        access.DefaultModelId.ShouldBeNull("no default can survive an empty allowed set");
    }

    [Fact]
    public async Task The_User_List_Should_Narrow_The_Tenant_List()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a", "model-b"], null));
        db.AiUserModelAccess.Add(AiUserModelAccess.Create(_userId, ["model-b"]));
        await db.SaveChangesAsync();
        AiModelAccessService service = CreateService(db);

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.AllowedModelIds.ShouldBe(new[] { "model-b" });
    }

    [Fact]
    public async Task A_Saved_Id_That_Drifted_Out_Of_The_Catalog_Should_Be_Dropped()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a", "retired"], null));
        await db.SaveChangesAsync();
        AiModelAccessService service = CreateService(db);

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.AllowedModelIds.ShouldBe(new[] { "model-a" });
    }

    [Fact]
    public async Task The_Db_Tenant_Default_Should_Win_Over_Config_And_Platform()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a", "model-b"], "model-b"));
        await db.SaveChangesAsync();
        AiOptions options = Catalog();
        options.Tenants[AiTestHarness.TenantA] = new AiTenantOptions { DefaultModel = "model-a" };
        AiModelAccessService service = CreateService(db, options);

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.DefaultModelId.ShouldBe("model-b");
    }

    [Fact]
    public async Task A_Default_The_User_May_Not_Use_Should_Fall_Through_To_The_Platform_Default()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a", "model-b"], "model-b"));
        db.AiUserModelAccess.Add(AiUserModelAccess.Create(_userId, ["model-a"]));
        await db.SaveChangesAsync();
        AiModelAccessService service = CreateService(db);

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.DefaultModelId.ShouldBe("model-a", "the DB default is outside the user's set, so the chain falls through");
    }

    [Fact]
    public async Task An_Unconfigured_Default_Should_Be_Skipped()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a", "model-c"], "model-c"));
        await db.SaveChangesAsync();
        AiModelAccessService service = CreateService(db);

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.DefaultModelId.ShouldBe("model-a", "model-c's provider has no endpoint/key");
    }

    [Fact]
    public async Task Tenant_Rows_Should_Not_Leak_Across_Tenants()
    {
        await using AiDbContext dbA = _harness.CreateContext(AiTestHarness.TenantA);
        dbA.AiTenantModelSettings.Add(AiTenantModelSettings.Create([], null));
        await dbA.SaveChangesAsync();

        await using AiDbContext dbB = _harness.CreateContext(AiTestHarness.TenantB);
        _currentUser.GetTenant().Returns(AiTestHarness.TenantB);
        AiModelAccessService service = new(dbB, _currentUser, Options.Create(Catalog()));

        AiModelAccess access = await service.ResolveForCurrentUserAsync();

        access.AllowedModelIds.Count.ShouldBe(3, "tenant B has no row and inherits the catalog");
    }

    [Fact]
    public async Task GetTenantEffectiveModels_Should_Be_The_Catalog_Narrowed_By_The_Tenant_Row()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-b", "model-c"], null));
        await db.SaveChangesAsync();
        AiModelAccessService service = CreateService(db);

        IReadOnlySet<string> effective = await service.GetTenantEffectiveModelsAsync();

        effective.ShouldBe(new[] { "model-b", "model-c" }, ignoreOrder: true);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("model-a", true)]
    [InlineData("model-c", false)] // in the catalog but unconfigured
    [InlineData("ghost", false)]
    public async Task IsModelAllowed_Should_Gate_On_Access_And_Configuration(string? modelId, bool expected)
    {
        await using AiDbContext db = _harness.CreateContext();
        AiModelAccessService service = CreateService(db);

        (await service.IsModelAllowedAsync(modelId)).ShouldBe(expected);
    }

    [Fact]
    public async Task IsModelAllowed_Should_Reject_A_Model_The_Tenant_Denies()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a"], null));
        await db.SaveChangesAsync();
        AiModelAccessService service = CreateService(db);

        (await service.IsModelAllowedAsync("model-b")).ShouldBeFalse();
    }
}