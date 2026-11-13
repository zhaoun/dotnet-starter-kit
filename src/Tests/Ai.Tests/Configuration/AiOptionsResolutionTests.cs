using FSH.Modules.Ai;

namespace Ai.Tests.Configuration;

/// <summary>
/// The shared resolution chain the factory, the chat service and the model catalog all call. Pinning
/// the priority here keeps the three from drifting apart: a conversation pin beats the tenant default,
/// which beats the platform default.
/// </summary>
public sealed class AiOptionsResolutionTests
{
    private static AiOptions Catalog() => new()
    {
        DefaultModel = "platform-default",
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://api.provider.test/v1", ApiKey = "sk-test" },
            ["empty"] = new AiProviderOptions { Endpoint = "", ApiKey = "" },
        },
        Models =
        {
            ["platform-default"] = new AiModelOptions { Provider = "openai", Model = "vendor-pd" },
            ["tenant-default"] = new AiModelOptions { Provider = "openai", Model = "vendor-td" },
            ["pinned"] = new AiModelOptions { Provider = "openai", Model = "vendor-pin" },
            ["unconfigured"] = new AiModelOptions { Provider = "empty", Model = "vendor-x" },
        },
        Tenants = { ["acme"] = new AiTenantOptions { DefaultModel = "tenant-default" } },
    };

    [Fact]
    public void ResolveEffectiveModelId_Should_Prefer_The_Conversation_Pin()
    {
        Catalog().ResolveEffectiveModelId("pinned", "acme").ShouldBe("pinned");
    }

    [Fact]
    public void ResolveEffectiveModelId_Should_Prefer_The_Tenant_Default_Over_The_Platform()
    {
        Catalog().ResolveEffectiveModelId(null, "acme").ShouldBe("tenant-default");
    }

    [Fact]
    public void ResolveEffectiveModelId_Should_Fall_Back_To_The_Platform_Default()
    {
        Catalog().ResolveEffectiveModelId(null, "unknown-tenant").ShouldBe("platform-default");
    }

    [Fact]
    public void ResolveEffectiveModelId_Should_Return_Null_When_Nothing_Is_Set()
    {
        new AiOptions().ResolveEffectiveModelId(null, "acme").ShouldBeNull();
    }

    [Fact]
    public void ResolveEffectiveModelId_Should_Treat_A_Blank_Pin_As_Unset()
    {
        Catalog().ResolveEffectiveModelId("   ", "acme").ShouldBe("tenant-default");
    }

    [Fact]
    public void IsConfigured_Should_Be_True_Only_When_The_Provider_Has_Endpoint_And_Key()
    {
        AiOptions options = Catalog();

        options.IsConfigured("pinned").ShouldBeTrue();
        options.IsConfigured("unconfigured").ShouldBeFalse("the provider has no endpoint or key");
        options.IsConfigured("ghost").ShouldBeFalse("the model is not in the catalog");
    }

    [Fact]
    public void IsConfigured_Should_Accept_A_Protected_Key()
    {
        AiOptions options = Catalog();
        options.Providers["openai"].ApiKey = null;
        options.Providers["openai"].ProtectedApiKey = "ciphertext";

        options.IsConfigured("pinned").ShouldBeTrue();
    }

    [Fact]
    public void ResolveModel_Should_Be_Case_Insensitive()
    {
        Catalog().ResolveModel("PINNED").ShouldNotBeNull();
    }

    [Fact]
    public void ResolveProvider_Should_Return_Null_For_A_Dangling_Reference()
    {
        var options = new AiOptions { Models = { ["m"] = new AiModelOptions { Provider = "ghost" } } };

        options.ResolveProvider(options.ResolveModel("m")).ShouldBeNull();
    }
}