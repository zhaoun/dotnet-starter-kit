using FSH.Modules.Ai.Contracts.Authorization;
using Shouldly;
using Xunit;

namespace Ai.Tests.Authorization;

public sealed class AiSandboxMonitoringPermissionTests
{
    [Fact]
    public void MonitorSandboxes_Should_Be_RootOnly()
    {
        FSH.Framework.Shared.Constants.FshPermission permission = AiPermissions.All
            .Single(p => p.Name == AiPermissions.Ai.MonitorSandboxes);

        permission.IsRoot.ShouldBeTrue();
        permission.IsBasic.ShouldBeFalse();
    }

    [Fact]
    public void MonitorPlatform_Should_Be_RootOnly()
    {
        FSH.Framework.Shared.Constants.FshPermission permission = AiPermissions.All
            .Single(p => p.Name == AiPermissions.Ai.MonitorPlatform);

        permission.IsRoot.ShouldBeTrue();
        permission.IsBasic.ShouldBeFalse();
    }

    [Fact]
    public void ManageExtensions_Should_Be_RootOnly()
    {
        FSH.Framework.Shared.Constants.FshPermission permission = AiPermissions.All
            .Single(p => p.Name == AiPermissions.Ai.ManageExtensions);

        permission.IsRoot.ShouldBeTrue();
        permission.IsBasic.ShouldBeFalse();
    }
}
