using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiTenantModels;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiUserModels;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Validators;

/// <summary>
/// The access validators are the 400 boundary of the grant chain: a tenant may only grant catalog
/// models, a user may only be granted what the tenant has, and a conversation pin must be granted —
/// not merely configured. The localized message keys are pinned so a renamed key fails here.
/// </summary>
public sealed class AiModelAccessValidatorTests : IDisposable
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly IStringLocalizer<AiResources> _localizer = AiResourcesLocalizerFactory.Create();
    private readonly Guid _userId = Guid.CreateVersion7();
    private AiDbContext? _db;

    public void Dispose() => _db?.Dispose();

    private static AiOptions Catalog() => new()
    {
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

    private AiModelAccessService CreateService(AiOptions? options = null)
    {
        _db = _harness.CreateContext();
        _currentUser.GetUserId().Returns(_userId);
        _currentUser.GetTenant().Returns(AiTestHarness.TenantA);
        return new AiModelAccessService(_db, _currentUser, Options.Create(options ?? Catalog()));
    }

    private UpdateAiTenantModelsCommandValidator CreateTenantValidator(AiOptions? options = null) =>
        new(Options.Create(options ?? Catalog()), _localizer);

    private UpdateAiUserModelsCommandValidator CreateUserValidator(AiOptions? options = null) =>
        new(CreateService(options), _localizer);

    // ── Tenant grant ──────────────────────────────────────────────────────

    [Fact]
    public async Task Tenant_Should_Accept_A_Catalog_Subset_With_A_Default_In_The_List()
    {
        var result = await CreateTenantValidator()
            .ValidateAsync(new UpdateAiTenantModelsCommand(["model-a", "model-b"], "model-a"));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task Tenant_Should_Accept_An_Empty_List_As_Disabled()
    {
        var result = await CreateTenantValidator()
            .ValidateAsync(new UpdateAiTenantModelsCommand([], null));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task Tenant_Should_Reject_A_Model_Outside_The_Catalog()
    {
        var result = await CreateTenantValidator()
            .ValidateAsync(new UpdateAiTenantModelsCommand(["ghost"], null));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.ErrorMessage == _localizer["Ai.ModelNotInCatalog"].Value);
    }

    [Fact]
    public async Task Tenant_Should_Reject_A_Default_Outside_The_List()
    {
        var result = await CreateTenantValidator()
            .ValidateAsync(new UpdateAiTenantModelsCommand(["model-a"], "model-b"));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.ErrorMessage == _localizer["Ai.DefaultModelNotInList"].Value);
    }

    [Fact]
    public async Task Tenant_Should_Reject_A_List_Over_The_Column_Bound()
    {
        // One catalog key longer than the CSV column: the membership rule passes, the bound must not.
        string longId = new('m', 5000);
        AiOptions options = Catalog();
        options.Models[longId] = new AiModelOptions { Provider = "openai", Model = "vendor-long" };

        var result = await CreateTenantValidator(options)
            .ValidateAsync(new UpdateAiTenantModelsCommand([longId], null));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.ErrorMessage == _localizer["Ai.ModelsListTooLong"].Value);
    }

    // ── User grant ────────────────────────────────────────────────────────

    [Fact]
    public async Task User_Should_Accept_Models_Within_The_Tenant_Set()
    {
        AiModelAccessService service = CreateService();
        _db!.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a", "model-b"], null));
        await _db.SaveChangesAsync();

        var result = await new UpdateAiUserModelsCommandValidator(service, _localizer)
            .ValidateAsync(new UpdateAiUserModelsCommand(_userId, ["model-a"]));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task User_Should_Reject_Models_Beyond_The_Tenant_Set()
    {
        AiModelAccessService service = CreateService();
        _db!.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a"], null));
        await _db.SaveChangesAsync();

        var result = await new UpdateAiUserModelsCommandValidator(service, _localizer)
            .ValidateAsync(new UpdateAiUserModelsCommand(_userId, ["model-b"]));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.ErrorMessage == _localizer["Ai.UserModelsExceedTenant"].Value);
    }

    [Fact]
    public async Task User_Should_Accept_Any_Catalog_Model_When_The_Tenant_Inherits()
    {
        var result = await CreateUserValidator()
            .ValidateAsync(new UpdateAiUserModelsCommand(_userId, ["model-b"]));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task User_Should_Accept_An_Empty_List_As_Disabled()
    {
        var result = await CreateUserValidator()
            .ValidateAsync(new UpdateAiUserModelsCommand(_userId, []));

        result.IsValid.ShouldBeTrue();
    }

    // ── Conversation pin ──────────────────────────────────────────────────

    [Fact]
    public async Task CreateConversation_Should_Reject_A_Configured_Model_The_Tenant_Denies()
    {
        // model-b is fully configured, so the shape rule passes — the access rule must still fire.
        AiModelAccessService service = CreateService();
        _db!.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-a"], null));
        await _db.SaveChangesAsync();
        var validator = new CreateAiConversationCommandValidator(
            Options.Create(Catalog()), service, _localizer);

        var result = await validator.ValidateAsync(new CreateAiConversationCommand("t", "model-b"));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.ErrorMessage == _localizer["Ai.ModelForbidden"].Value);
    }

    // ── Send shape ────────────────────────────────────────────────────────

}