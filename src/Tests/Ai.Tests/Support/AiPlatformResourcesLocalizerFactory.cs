using FSH.Modules.Ai.Platform.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace Ai.Tests.Support;

internal static class AiPlatformResourcesLocalizerFactory
{
    public static IStringLocalizer<AiPlatformResources> Create()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddLocalization(o => o.ResourcesPath = "");
        return services.BuildServiceProvider().GetRequiredService<IStringLocalizer<AiPlatformResources>>();
    }
}
