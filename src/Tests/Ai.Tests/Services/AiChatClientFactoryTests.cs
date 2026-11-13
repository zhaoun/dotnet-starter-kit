using System.Net;
using System.Text.RegularExpressions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Exceptions;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services;

/// <summary>
/// The resolution order is the factory's whole contract: a catalog model id selects a provider and a
/// vendor model, with a localized 503 when the pair leaves a hole. Plus the cache, which is what keeps
/// a turn from allocating a fresh HTTP pipeline.
/// </summary>
public sealed partial class AiChatClientFactoryTests
{
    private const string ModelId = "gpt-4o-mini";
    private const string Endpoint = "https://platform.provider.test/v1";
    private const string Key = "sk-platform";
    private const string VendorModel = "gpt-4o-mini-2024";

    private readonly AiSecretProtector _protector = new(new EphemeralDataProtectionProvider());
    private readonly ILogger<AiChatClientFactory> _logger = Substitute.For<ILogger<AiChatClientFactory>>();
    private readonly IChatClient _fakeClient = Substitute.For<IChatClient>();

    private AiResolvedProvider? _captured;

    private static AiOptions Configured() => new()
    {
        TimeoutSeconds = 120,
        MaxIterations = 8,
        DefaultModel = ModelId,
        Providers = { ["openai"] = new AiProviderOptions { Endpoint = Endpoint, ApiKey = Key } },
        Models =
        {
            [ModelId] = new AiModelOptions { Provider = "openai", Model = VendorModel, DisplayName = "GPT-4o mini" },
        },
    };

    private AiChatClientFactory CreateCapturingFactory(AiOptions options) =>
        new(Options.Create(options), _protector, _logger, resolved =>
        {
            _captured = resolved;
            return _fakeClient;
        });

    private AiResolvedProvider Resolve(AiOptions options, string catalogModelId)
    {
        IChatClient client = CreateCapturingFactory(options).CreateChatClient(catalogModelId);

        client.ShouldBeSameAs(_fakeClient, "the factory must hand back exactly what its builder produced");
        AiResolvedProvider? captured = _captured;
        captured.ShouldNotBeNull();
        return captured;
    }

    [Fact]
    public void CreateChatClient_Should_Resolve_The_Provider_And_Vendor_Model_For_A_Catalog_Id()
    {
        AiResolvedProvider resolved = Resolve(Configured(), ModelId);

        resolved.Endpoint.ShouldBe(Endpoint);
        resolved.ApiKey.ShouldBe(Key);
        resolved.ChatModel.ShouldBe(VendorModel, "the client talks to the vendor model string, not the catalog id");
        resolved.MaxIterations.ShouldBe(8);
        resolved.TimeoutSeconds.ShouldBe(120);
    }

    [Fact]
    public void CreateChatClient_Should_Use_The_Model_Timeout_Over_The_Platform_Default()
    {
        AiOptions options = Configured();
        options.Models[ModelId].TimeoutSeconds = 45;

        Resolve(options, ModelId).TimeoutSeconds.ShouldBe(45);
    }

    [Fact]
    public void CreateChatClient_Should_Unprotect_A_Protected_Provider_ApiKey()
    {
        AiOptions options = Configured();
        options.Providers["openai"].ApiKey = null;
        options.Providers["openai"].ProtectedApiKey = _protector.Protect(Key);

        Resolve(options, ModelId).ApiKey.ShouldBe(Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateChatClient_Should_Throw_AiNotConfigured_When_The_Provider_Key_Is_Missing(string? apiKey)
    {
        AiOptions options = Configured();
        options.Providers["openai"].ApiKey = apiKey;

        AiNotConfiguredException ex = Should.Throw<AiNotConfiguredException>(() => Resolve(options, ModelId));

        ex.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        ex.MessageKey.ShouldBe("Ai.NotConfigured");
        ex.ResourceSource.ShouldBe(typeof(AiResources), "the key has to resolve against the Ai catalog, not Core");
    }

    [Fact]
    public void CreateChatClient_Should_Throw_AiNotConfigured_When_The_Endpoint_Is_Missing()
    {
        AiOptions options = Configured();
        options.Providers["openai"].Endpoint = null;

        Should.Throw<AiNotConfiguredException>(() => Resolve(options, ModelId));
    }

    [Fact]
    public void CreateChatClient_Should_Throw_AiNotConfigured_When_The_Vendor_Model_Is_Missing()
    {
        AiOptions options = Configured();
        options.Models[ModelId].Model = null;

        Should.Throw<AiNotConfiguredException>(() => Resolve(options, ModelId));
    }

    [Fact]
    public void CreateChatClient_Should_Throw_AiNotConfigured_When_The_Catalog_Id_Is_Unknown()
    {
        Should.Throw<AiNotConfiguredException>(() => Resolve(Configured(), "ghost"));
    }

    [Fact]
    public void CreateChatClient_Should_Compute_A_Stable_Endpoint_Hash()
    {
        AiResolvedProvider first = Resolve(Configured(), ModelId);
        AiResolvedProvider second = Resolve(Configured(), ModelId);

        first.EndpointHash.ShouldBe(second.EndpointHash);
        EndpointHashRegex().IsMatch(first.EndpointHash)
            .ShouldBeTrue("a SHA-256 hex digest is what a later slice compares before resuming a session");
        first.EndpointHash.ShouldNotContain("provider");
    }

    [Fact]
    public void CreateChatClient_Should_Hash_Different_Endpoints_Differently()
    {
        AiOptions options = Configured();
        options.Providers["other"] = new AiProviderOptions { Endpoint = "https://other.provider.test/v1", ApiKey = Key };
        options.Models["other-model"] = new AiModelOptions { Provider = "other", Model = VendorModel };

        Resolve(options, "other-model").EndpointHash
            .ShouldNotBe(Resolve(Configured(), ModelId).EndpointHash);
    }

    [Fact]
    public void CreateChatClient_Should_Reuse_One_Pipeline_For_The_Same_Provider_Config()
    {
        // The cache is the point of the factory being a singleton: OpenAIClient allocates an HTTP
        // pipeline per instance, so one per turn would exhaust sockets under load.
        int builds = 0;
        var factory = new AiChatClientFactory(
            Options.Create(Configured()), _protector, _logger, _ =>
            {
                builds++;
                return Substitute.For<IChatClient>();
            });

        IChatClient first = factory.CreateChatClient(ModelId);
        IChatClient second = factory.CreateChatClient(ModelId);

        first.ShouldBeSameAs(second);
        builds.ShouldBe(1);
    }

    [Fact]
    public void CreateChatClient_Should_Share_A_Pipeline_Between_Catalog_Ids_On_The_Same_Config()
    {
        // Two catalog ids pointed at the same provider config and vendor model share one pipeline: the
        // cache key deliberately excludes the catalog id, so it is bounded by provider configurations.
        AiOptions options = Configured();
        options.Models["alias"] = new AiModelOptions { Provider = "openai", Model = VendorModel, DisplayName = "Alias" };
        var factory = new AiChatClientFactory(
            Options.Create(options), _protector, _logger, _ => Substitute.For<IChatClient>());

        factory.CreateChatClient(ModelId).ShouldBeSameAs(factory.CreateChatClient("alias"));
    }

    [Fact]
    public void CreateChatClient_Should_Not_Share_A_Pipeline_Across_Different_Vendor_Models()
    {
        AiOptions options = Configured();
        options.Models["other"] = new AiModelOptions { Provider = "openai", Model = "gpt-4o", DisplayName = "GPT-4o" };
        var factory = new AiChatClientFactory(
            Options.Create(options), _protector, _logger, _ => Substitute.For<IChatClient>());

        factory.CreateChatClient(ModelId).ShouldNotBeSameAs(factory.CreateChatClient("other"));
    }

    [Fact]
    public void CreateChatClient_Should_Not_Share_A_Pipeline_Across_Different_Keys()
    {
        AiOptions options = Configured();
        options.Providers["other"] = new AiProviderOptions { Endpoint = Endpoint, ApiKey = "sk-other" };
        options.Models["other"] = new AiModelOptions { Provider = "other", Model = VendorModel };
        var factory = new AiChatClientFactory(
            Options.Create(options), _protector, _logger, _ => Substitute.For<IChatClient>());

        factory.CreateChatClient(ModelId).ShouldNotBeSameAs(factory.CreateChatClient("other"));
    }

    [Fact]
    public void CreateChatClient_Should_Build_A_Real_Client_For_An_Unreachable_Endpoint()
    {
        // Public ctor, real construction path. Nothing is sent: building an OpenAIClient and its chat
        // client is lazy, so this proves the wiring constructs against a configured base_url without a
        // provider or network.
        var factory = new AiChatClientFactory(Options.Create(Configured()), _protector, _logger);

        factory.CreateChatClient(ModelId).ShouldBeAssignableTo<IChatClient>();
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex EndpointHashRegex();
}