using System.Text.Json;
using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiModels;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Features;

/// <summary>
/// The model catalog is access-filtered and read-only: it must hide unconfigured providers and models
/// the tenant/user may not use, mark the effective default, return an empty list (not a 503) when
/// nothing is configured, and never leak an endpoint, key or vendor model string.
/// </summary>
public sealed class GetAiModelsQueryHandlerTests : IDisposable
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private AiDbContext? _db;

    public void Dispose() => _db?.Dispose();

    private GetAiModelsQueryHandler CreateHandler(AiOptions options, string? tenantId = "tenant-alpha")
    {
        _currentUser.GetTenant().Returns(tenantId);
        _db = _harness.CreateContext(tenantId);
        IOptions<AiOptions> opts = Options.Create(options);
        return new GetAiModelsQueryHandler(opts, new AiModelAccessService(_db, _currentUser, opts));
    }

    private static AiOptions Catalog() => new()
    {
        DefaultModel = "gpt-4o-mini",
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://secret.endpoint.test/v1", ApiKey = "sk-super-secret" },
            ["empty"] = new AiProviderOptions { Endpoint = "", ApiKey = "" },
        },
        Models =
        {
            ["gpt-4o-mini"] = new AiModelOptions
            {
                Provider = "openai", Model = "secret-vendor-model", DisplayName = "GPT-4o mini",
                Capabilities = ["streaming", "usage"],
            },
            ["gpt-4o"] = new AiModelOptions
            {
                Provider = "openai", Model = "secret-vendor-4o", DisplayName = "GPT-4o",
                Capabilities = ["streaming"],
            },
            ["broken"] = new AiModelOptions { Provider = "empty", Model = "vendor-broken", DisplayName = "Broken" },
        },
    };

    [Fact]
    public async Task Handle_Should_Return_Only_Models_Whose_Provider_Is_Configured()
    {
        IReadOnlyList<AiModelDto> models = await CreateHandler(Catalog())
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Select(m => m.Id).ShouldBe(new[] { "gpt-4o", "gpt-4o-mini" },
            "the broken model's provider has no endpoint or key, so it must not appear");
    }

    [Fact]
    public async Task Handle_Should_Mark_The_Tenant_Default_As_IsDefault()
    {
        AiOptions options = Catalog();
        options.Tenants["tenant-alpha"] = new AiTenantOptions { DefaultModel = "gpt-4o" };

        IReadOnlyList<AiModelDto> models = await CreateHandler(options)
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Single(m => m.Id == "gpt-4o").IsDefault.ShouldBeTrue();
        models.Single(m => m.Id == "gpt-4o-mini").IsDefault.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_Fall_Back_To_The_Platform_Default_When_The_Tenant_Has_None()
    {
        IReadOnlyList<AiModelDto> models = await CreateHandler(Catalog())
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Single(m => m.Id == "gpt-4o-mini").IsDefault.ShouldBeTrue("the platform DefaultModel is gpt-4o-mini");
        models.Single(m => m.Id == "gpt-4o").IsDefault.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_Return_An_Empty_List_When_Nothing_Is_Configured()
    {
        IReadOnlyList<AiModelDto> models = await CreateHandler(new AiOptions())
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.ShouldBeEmpty("an unconfigured deployment gets 200 + [], not a 503");
    }

    [Fact]
    public async Task Handle_Should_Order_By_DisplayName()
    {
        AiOptions options = Catalog();
        options.Models["gpt-4o-mini"].DisplayName = "Zebra";
        options.Models["gpt-4o"].DisplayName = "Alpha";

        IReadOnlyList<AiModelDto> models = await CreateHandler(options)
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Select(m => m.DisplayName).ShouldBe(new[] { "Alpha", "Zebra" });
    }

    [Fact]
    public async Task Handle_Should_Carry_The_Declared_Capabilities()
    {
        IReadOnlyList<AiModelDto> models = await CreateHandler(Catalog())
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Single(m => m.Id == "gpt-4o-mini").Capabilities.ShouldBe(new[] { "streaming", "usage" });
    }

    [Fact]
    public async Task Handle_Should_Mark_Nothing_Default_When_The_Default_Model_Is_Unconfigured()
    {
        AiOptions options = Catalog();
        options.DefaultModel = "broken";

        IReadOnlyList<AiModelDto> models = await CreateHandler(options)
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.ShouldAllBe(m => !m.IsDefault, "the default points at a model that is filtered out");
    }

    [Fact]
    public async Task Handle_Should_Not_Leak_Endpoint_Key_Or_Vendor_Model_String()
    {
        IReadOnlyList<AiModelDto> models = await CreateHandler(Catalog())
            .Handle(new GetAiModelsQuery(), CancellationToken.None);

        string json = JsonSerializer.Serialize(models);

        json.ShouldNotContain("secret.endpoint");
        json.ShouldNotContain("sk-super-secret");
        json.ShouldNotContain("secret-vendor-model");
        json.ShouldNotContain("secret-vendor-4o");
        json.ShouldContain("gpt-4o-mini");
        json.ShouldContain("GPT-4o mini");
    }

    [Fact]
    public async Task Handle_Should_Narrow_The_Catalog_To_The_Tenant_Row()
    {
        GetAiModelsQueryHandler handler = CreateHandler(Catalog());
        _db!.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["gpt-4o"], null));
        await _db.SaveChangesAsync();

        IReadOnlyList<AiModelDto> models = await handler.Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Select(m => m.Id).ShouldBe(new[] { "gpt-4o" });
    }

    [Fact]
    public async Task Handle_Should_Narrow_Further_To_The_User_Row()
    {
        Guid userId = Guid.CreateVersion7();
        _currentUser.GetUserId().Returns(userId);
        GetAiModelsQueryHandler handler = CreateHandler(Catalog());
        _db!.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["gpt-4o", "gpt-4o-mini"], null));
        _db.AiUserModelAccess.Add(AiUserModelAccess.Create(userId, ["gpt-4o-mini"]));
        await _db.SaveChangesAsync();

        IReadOnlyList<AiModelDto> models = await handler.Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Select(m => m.Id).ShouldBe(new[] { "gpt-4o-mini" });
    }

    [Fact]
    public async Task Handle_Should_Return_Empty_When_The_Tenant_Disables_Everything()
    {
        GetAiModelsQueryHandler handler = CreateHandler(Catalog());
        _db!.AiTenantModelSettings.Add(AiTenantModelSettings.Create([], null));
        await _db.SaveChangesAsync();

        IReadOnlyList<AiModelDto> models = await handler.Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.ShouldBeEmpty("an empty tenant list is the disabled state, not an error");
    }

    [Fact]
    public async Task Handle_Should_Mark_The_Db_Tenant_Default_As_IsDefault()
    {
        GetAiModelsQueryHandler handler = CreateHandler(Catalog());
        _db!.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["gpt-4o", "gpt-4o-mini"], "gpt-4o"));
        await _db.SaveChangesAsync();

        IReadOnlyList<AiModelDto> models = await handler.Handle(new GetAiModelsQuery(), CancellationToken.None);

        models.Single(m => m.Id == "gpt-4o").IsDefault.ShouldBeTrue();
        models.Single(m => m.Id == "gpt-4o-mini").IsDefault.ShouldBeFalse();
    }
}