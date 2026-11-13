using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Services.Agent;
using NSubstitute;

namespace Ai.Tests.Services.Agent;

public sealed class AiAgentIsolationKeyProviderTests
{
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();

    [Fact]
    public async Task GetIsolationKeyAsync_Should_Combine_Tenant_And_User()
    {
        _currentUser.GetTenant().Returns("tenant-alpha");
        Guid userId = Guid.CreateVersion7();
        _currentUser.GetUserId().Returns(userId);

        string? key = await new AiAgentIsolationKeyProvider(_currentUser).GetIsolationKeyAsync();

        key.ShouldBe($"tenant-alpha:{userId}");
    }

    [Fact]
    public async Task GetIsolationKeyAsync_Should_Throw_When_The_Tenant_Is_Missing()
    {
        // A blank key would be accepted by the host as shared storage, which is unsafe for multi-user.
        _currentUser.GetTenant().Returns((string?)null);
        _currentUser.GetUserId().Returns(Guid.CreateVersion7());

        await Should.ThrowAsync<CustomException>(async () =>
            await new AiAgentIsolationKeyProvider(_currentUser).GetIsolationKeyAsync());
    }

    [Fact]
    public async Task GetIsolationKeyAsync_Should_Throw_When_The_User_Is_Missing()
    {
        _currentUser.GetTenant().Returns("tenant-alpha");
        _currentUser.GetUserId().Returns(Guid.Empty);

        await Should.ThrowAsync<CustomException>(async () =>
            await new AiAgentIsolationKeyProvider(_currentUser).GetIsolationKeyAsync());
    }
}