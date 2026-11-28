using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Platform.Localization;
using Microsoft.Extensions.Localization;
using Shouldly;
using Xunit;

namespace Ai.Tests.Features.PlatformSettings;

public sealed class AiOperatorSettingsPermissionTests
{
    [Fact]
    public void ManageSettings_Should_Be_RootOnly()
    {
        FSH.Framework.Shared.Constants.FshPermission permission = AiPermissions.All
            .Single(p => p.Name == AiPermissions.Ai.ManageSettings);

        permission.IsRoot.ShouldBeTrue();
        permission.IsBasic.ShouldBeFalse();
    }

    [Fact]
    public void Platform_Catalog_Should_Resolve_Validation_And_Conflict_Messages()
    {
        IStringLocalizer<AiPlatformResources> localizer = Ai.Tests.Support.AiPlatformResourcesLocalizerFactory.Create();

        localizer["Ai.SettingsConflict"].ResourceNotFound.ShouldBeFalse();
        localizer["Validation.AiMaxIterationsRange", 1, 50].ResourceNotFound.ShouldBeFalse();
    }
}
