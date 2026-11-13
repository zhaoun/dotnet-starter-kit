using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiUserModels;
using FSH.Modules.Ai.Services;
using FSH.Modules.Identity.Contracts.DTOs;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Features;

/// <summary>
/// The user access row is a singleton per (user, tenant): first write creates, later writes update,
/// and an empty list is the persisted "disabled" state.
/// </summary>
public sealed class UpdateAiUserModelsCommandHandlerTests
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
            ["model-a"] = new AiModelOptions { Provider = "openai", Model = "vendor-a" },
            ["model-b"] = new AiModelOptions { Provider = "openai", Model = "vendor-b" },
        },
    };

    private UpdateAiUserModelsCommandHandler CreateHandler(AiDbContext db)
    {
        _currentUser.GetUserId().Returns(_userId);
        _currentUser.GetTenant().Returns(AiTestHarness.TenantA);
        _userService.GetAsync(_userId.ToString(), Arg.Any<CancellationToken>())
            .Returns(new UserDto { Id = _userId.ToString() });
        IOptions<AiOptions> opts = Options.Create(Catalog());
        return new UpdateAiUserModelsCommandHandler(db, opts, new AiModelAccessService(db, _currentUser, opts), _userService);
    }

    [Fact]
    public async Task Handle_Should_Create_The_Row_On_First_Write()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiUserModelsDto dto = await CreateHandler(db).Handle(
            new UpdateAiUserModelsCommand(_userId, ["model-a"]), CancellationToken.None);

        dto.IsInherited.ShouldBeFalse();
        dto.AllowedModels.ShouldBe(new[] { "model-a" });
        (await db.AiUserModelAccess.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Handle_Should_Update_The_Same_Row_On_Later_Writes()
    {
        await using AiDbContext db = _harness.CreateContext();
        var handler = CreateHandler(db);
        await handler.Handle(new UpdateAiUserModelsCommand(_userId, ["model-a"]), CancellationToken.None);

        AiUserModelsDto dto = await handler.Handle(
            new UpdateAiUserModelsCommand(_userId, ["model-b"]), CancellationToken.None);

        (await db.AiUserModelAccess.CountAsync()).ShouldBe(1, "upsert must not accumulate rows");
        dto.AllowedModels.ShouldBe(new[] { "model-b" });
    }

    [Fact]
    public async Task Handle_Should_Persist_An_Empty_List_As_Disabled()
    {
        await using AiDbContext db = _harness.CreateContext();

        AiUserModelsDto dto = await CreateHandler(db).Handle(
            new UpdateAiUserModelsCommand(_userId, []), CancellationToken.None);

        dto.IsInherited.ShouldBeFalse();
        dto.AllowedModels.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_Should_Stamp_The_Ambient_Tenant()
    {
        await using AiDbContext db = _harness.CreateContext(AiTestHarness.TenantA);

        await CreateHandler(db).Handle(new UpdateAiUserModelsCommand(_userId, ["model-a"]), CancellationToken.None);

        string? tenantId = await db.AiUserModelAccess
            .IgnoreQueryFilters()
            .Select(row => EF.Property<string>(row, "TenantId"))
            .SingleAsync();
        tenantId.ShouldBe(AiTestHarness.TenantA);
    }
}