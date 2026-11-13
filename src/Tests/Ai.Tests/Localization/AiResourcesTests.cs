using Ai.Tests.Support;
using FSH.Modules.Ai.Localization;
using Microsoft.Extensions.Localization;

namespace Ai.Tests.Localization;

/// <summary>
/// The catalog is discovered by manifest name, so a wrong one does not fail loudly — every key silently
/// falls back to English and <c>Architecture.Tests</c> stops guarding the module. These tests pin the
/// wiring and the three keys the first slice throws.
/// </summary>
public sealed class AiResourcesTests
{
    [Fact]
    public void Embedded_Manifest_Should_Match_The_Marker_FullName()
    {
        // ResourcesPath is "" (co-located), so the manifest has to be the marker's full type name.
        typeof(AiResources).Assembly.GetManifestResourceNames()
            .ShouldContain("FSH.Modules.Ai.Localization.AiResources.resources");
    }

    [Theory]
    [InlineData("Ai.NotConfigured")]
    [InlineData("Ai.ConversationNotFound")]
    [InlineData("Ai.CreatorRequired")]
    [InlineData("Ai.ConversationArchived")]
    [InlineData("Ai.UsageBudgetExceeded")]
    [InlineData("Ai.TurnFailed")]
    [InlineData("Ai.ModelNotFound")]
    [InlineData("Ai.ModelUnavailable")]
    [InlineData("Ai.ProviderNotConfigured")]
    [InlineData("Ai.BalanceRequestFailed")]
    [InlineData("Ai.ModelNotInCatalog")]
    [InlineData("Ai.DefaultModelNotInList")]
    [InlineData("Ai.UserModelsExceedTenant")]
    [InlineData("Ai.ModelsListTooLong")]
    [InlineData("Ai.ModelForbidden")]
    public void Neutral_Catalog_Should_Resolve_Every_Key_The_Module_Throws(string key)
    {
        IStringLocalizer<AiResources> localizer = AiResourcesLocalizerFactory.Create();

        LocalizedString resolved = localizer[key];

        resolved.ResourceNotFound.ShouldBeFalse($"'{key}' is used by code but missing from AiResources.resx");
        resolved.Value.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Parameterized_Key_Should_Format_Its_Argument()
    {
        IStringLocalizer<AiResources> localizer = AiResourcesLocalizerFactory.Create();
        Guid id = Guid.CreateVersion7();

        string message = localizer["Ai.ConversationNotFound", id];

        message.ShouldContain(id.ToString());
        // The placeholder must be substituted, not left in the body.
        message.ShouldNotContain("{0}");
    }
}
