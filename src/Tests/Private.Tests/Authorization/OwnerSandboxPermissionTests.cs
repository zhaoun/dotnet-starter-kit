using FSH.Modules.Private.Owner.Contracts.Authorization;
using Shouldly;
using Xunit;

namespace Private.Tests.Authorization;

public sealed class OwnerSandboxPermissionTests
{
    [Fact]
    public void SandboxView_Should_Be_OwnerOnly_And_Not_Basic()
    {
        FSH.Framework.Shared.Constants.FshPermission permission = OwnerPermissions.All
            .Single(p => p.Name == OwnerPermissions.System.SandboxView);

        permission.IsBasic.ShouldBeFalse();
        permission.IsRoot.ShouldBeFalse();
    }

    [Fact]
    public void ManageAiExtensions_Should_Be_OwnerOnly_And_Not_Basic()
    {
        FSH.Framework.Shared.Constants.FshPermission permission = OwnerPermissions.All
            .Single(p => p.Name == OwnerPermissions.System.AiExtensionsManage);

        permission.IsBasic.ShouldBeFalse();
        permission.IsRoot.ShouldBeFalse();
    }
}
