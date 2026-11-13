using FSH.Modules.Ai.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace Ai.Tests.Support;

/// <summary>
/// Builds a REAL <c>IStringLocalizer&lt;AiResources&gt;</c> bound to the embedded resx catalog
/// (ResourcesPath="" — co-located marker + resx), so a test that resolves a key exercises the actual
/// catalog rather than a stub. A wrong manifest name shows up here as ResourceNotFound.
/// </summary>
internal static class AiResourcesLocalizerFactory
{
    public static IStringLocalizer<AiResources> Create()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(o => o.ResourcesPath = "");
        return services.BuildServiceProvider().GetRequiredService<IStringLocalizer<AiResources>>();
    }
}
