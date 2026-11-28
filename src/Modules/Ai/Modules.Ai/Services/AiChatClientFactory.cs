using System.ClientModel;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FSH.Modules.Ai.Exceptions;
using FSH.Modules.Ai.Localization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;

namespace FSH.Modules.Ai.Services;

/// <summary>
/// Builds the <see cref="IChatClient"/> a request should talk to, by resolving a catalog model id to its
/// provider. Singleton: it holds no per-request state (the model id is an argument) and it caches built
/// clients, because <see cref="OpenAIClient"/> allocates its own HTTP pipeline per instance and
/// constructing one per turn would exhaust sockets.
/// </summary>
public interface IAiChatClientFactory
{
    /// <summary>
    /// Resolves and builds (or reuses) the chat client for the catalog model id <paramref name="catalogModelId"/>.
    /// </summary>
    /// <exception cref="AiNotConfiguredException">
    /// The model is absent from the catalog, or its provider supplies no endpoint, key or vendor model.
    /// </exception>
    IChatClient CreateChatClient(string catalogModelId);
}

/// <summary>
/// Resolution: a catalog model id selects an <see cref="AiModelOptions"/> entry, which pins a provider
/// (<see cref="AiProviderOptions"/>) and a vendor model string. The endpoint, key and vendor model come
/// from that provider/model pair; the timeout is the model's override or the platform default. It fails
/// only when the model is absent or the provider supplies no endpoint, key or vendor model.
///
/// The cache key is endpoint hash + vendor model + key digest, deliberately <b>not</b> the catalog id:
/// two catalog entries pointed at the same provider configuration and vendor model share one pipeline,
/// which bounds the cache by distinct provider configurations rather than by catalog size.
///
/// <para>
/// No eviction this phase, on purpose: configuration is the single source of truth and only changes on
/// redeploy, which restarts the process and clears the cache. The entry count is therefore bounded by
/// the deployed catalog and cannot grow unbounded at runtime.
/// </para>
/// </summary>
public sealed class AiChatClientFactory : IAiChatClientFactory
{
    private readonly AiOptions _options;
    private readonly IAiSecretProtector _secretProtector;
    private readonly ILogger<AiChatClientFactory> _logger;
    private readonly Func<AiResolvedProvider, IChatClient> _clientBuilder;

    // Lazy so a race builds one client instead of several, only one of which would ever be disposed.
    private readonly ConcurrentDictionary<string, Lazy<IChatClient>> _clients = new(StringComparer.Ordinal);

    public AiChatClientFactory(
        IOptions<AiOptions> options,
        IAiSecretProtector secretProtector,
        ILogger<AiChatClientFactory> logger)
        : this(options, secretProtector, logger, resolved => BuildOpenAiChatClient(resolved, logger))
    {
    }

    /// <summary>
    /// Test seam: lets the caller substitute client construction so resolution can be asserted without
    /// a provider. Internal, reachable from Ai.Tests through InternalsVisibleTo.
    /// </summary>
    internal AiChatClientFactory(
        IOptions<AiOptions> options,
        IAiSecretProtector secretProtector,
        ILogger<AiChatClientFactory> logger,
        Func<AiResolvedProvider, IChatClient> clientBuilder)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(secretProtector);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(clientBuilder);

        _options = options.Value;
        _secretProtector = secretProtector;
        _logger = logger;
        _clientBuilder = clientBuilder;
    }

    public IChatClient CreateChatClient(string catalogModelId)
    {
        AiResolvedProvider resolved = ResolveProvider(catalogModelId);
        string cacheKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{resolved.EndpointHash}:{resolved.ChatModel}:{Hash(resolved.ApiKey)}");

        // Endpoint hash and vendor model, never the key and never the raw endpoint: this line is what an
        // operator reads to find out which provider a catalog model actually landed on.
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug(
                "Resolved the AI provider for model {ModelId}: endpoint {EndpointHash}, model {ChatModel}",
                catalogModelId,
                resolved.EndpointHash,
                resolved.ChatModel);
        }

        return _clients.GetOrAdd(cacheKey, _ => new Lazy<IChatClient>(() => _clientBuilder(resolved))).Value;
    }

    internal AiResolvedProvider ResolveProvider(string catalogModelId)
    {
        AiModelOptions? model = _options.ResolveModel(catalogModelId);
        AiProviderOptions? provider = _options.ResolveProvider(model);

        string? endpoint = provider?.Endpoint;
        string? apiKey = ResolveProviderApiKey(provider);
        string? vendorModel = model?.Model;

        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(vendorModel))
        {
            throw new AiNotConfiguredException().Localized<AiResources>("Ai.NotConfigured");
        }

        string trimmedEndpoint = endpoint.Trim();
        string trimmedModel = vendorModel.Trim();

        return new AiResolvedProvider(
            trimmedEndpoint,
            apiKey,
            trimmedModel,
            model!.TimeoutSeconds ?? _options.TimeoutSeconds,
            Hash(trimmedEndpoint));
    }

    /// <summary>
    /// A provider key arrives either as ciphertext (the form safe to keep in source control) or as
    /// plaintext (a development convenience). Ciphertext wins when both are present — <see cref="AiOptions"/>
    /// rejects that combination at startup, so reaching it here means configuration was mutated after
    /// validation.
    /// </summary>
    private string? ResolveProviderApiKey(AiProviderOptions? provider)
    {
        if (provider is null)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(provider.ProtectedApiKey)
            ? provider.ApiKey
            : _secretProtector.Unprotect(provider.ProtectedApiKey);
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static IChatClient BuildOpenAiChatClient(AiResolvedProvider resolved, ILogger<AiChatClientFactory> logger)
    {
#pragma warning disable CA2000 // Ownership transfers to the returned client: OpenAIClient -> ChatClient
                               // -> OpenAIChatClient is a single pipeline, cached for the process lifetime.
        var openAiOptions = new OpenAIClientOptions
        {
            Endpoint = new Uri(resolved.Endpoint),
            NetworkTimeout = TimeSpan.FromSeconds(resolved.TimeoutSeconds),
            Transport = new AiReasoningPipelineTransport(new HttpClient(), logger),
        };

        var openAiClient = new OpenAIClient(new ApiKeyCredential(resolved.ApiKey), openAiOptions);
#pragma warning restore CA2000

        return openAiClient.GetChatClient(resolved.ChatModel).AsIChatClient();
    }
}
