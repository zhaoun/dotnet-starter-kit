using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiUserModels;
using FSH.Modules.Ai.Services;
using FSH.Modules.Identity.Contracts.DTOs;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Features;

/// <summary>
/// The tenant-admin read side: the catalog is the tenant's effective set, a missing user row inherits
/// it, and a foreign userId is a 404 from the tenant-filtered Identity lookup — never a cross-tenant read.
/// </summary>
public sealed class GetAiUserModelsQueryHandlerTests
{
    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly Guid _userId = Guid.CreateVersion7();

    private static AiOptions Catalog() => new()
    {
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://provider.test/v1", ApiKey = "sk-test" },
        },
        Models =
        {
            ["model-a"] = new AiModelOptions { Provider = "openai", Model = "vendor-a", DisplayName = "Model A" },
            ["model-b"] = new AiModelOptions { Provider = "openai", Model = "vendor-b", DisplayName = "Model B" },
        },
    };

    private GetAiUserModelsQueryHandler CreateHandler(AiDbContext db)
    {
        _currentUser.GetUserId().Returns(_userId);
        _currentUser.GetTenant().Returns(AiTestHarness.TenantA);
        _userService.GetAsync(_userId.ToString(), Arg.Any<CancellationToken>())
            .Returns(new UserDto { Id = _userId.ToString() });
        IOptions<AiOptions> opts = Options.Create(Catalog());
        return new GetAiUserModelsQueryHandler(db, opts, new AiModelAccessService(db, _currentUser, opts), _userService);
    }

    [Fact]
    public async Task Handle_Should_Inherit_The_Tenant_Set_When_The_User_Has_No_Row()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiUserModelsDto dto = await CreateHandler(db).Handle(new GetAiUserModelsQuery(_userId), CancellationToken.None);

        dto.IsInherited.ShouldBeTrue();
        dto.AllowedModels.ShouldBe(new[] { "model-a", "model-b" }, ignoreOrder: true);
        dto.Catalog.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Handle_Should_Narrow_The_Catalog_To_The_Tenant_Row()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiTenantModelSettings.Add(AiTenantModelSettings.Create(["model-b"], null));
        await db.SaveChangesAsync();

        AiUserModelsDto dto = await CreateHandler(db).Handle(new GetAiUserModelsQuery(_userId), CancellationToken.None);

        dto.Catalog.Select(m => m.Id).ShouldBe(new[] { "model-b" });
        dto.AllowedModels.ShouldBe(new[] { "model-b" });
    }

    [Fact]
    public async Task Handle_Should_Return_The_Saved_User_Selection()
    {
        await using AiDbContext db = _harness.CreateContext();
        db.AiUserModelAccess.Add(AiUserModelAccess.Create(_userId, ["model-a"]));
        await db.SaveChangesAsync();

        AiUserModelsDto dto = await CreateHandler(db).Handle(new GetAiUserModelsQuery(_userId), CancellationToken.None);

        dto.IsInherited.ShouldBeFalse();
        dto.AllowedModels.ShouldBe(new[] { "model-a" });
    }

    [Fact]
    public async Task Handle_Should_Throw_NotFound_For_A_User_Outside_The_Tenant()
    {
        await using AiDbContext db = _harness.CreateContext();
        var handler = CreateHandler(db);
        Guid foreign = Guid.CreateVersion7();
        _userService.GetAsync(foreign.ToString(), Arg.Any<CancellationToken>())
            .Returns<Task<UserDto>>(_ => throw new NotFoundException("user not found"));

        await Should.ThrowAsync<NotFoundException>(
            () => handler.Handle(new GetAiUserModelsQuery(foreign), CancellationToken.None).AsTask());
    }
}