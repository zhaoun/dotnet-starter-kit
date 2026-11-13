using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Localization;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services;

/// <summary>
/// Reads a configured provider's account balance from the vendor. Operator monitoring only; the
/// provider key is used server-side and never leaves the process.
/// </summary>
public interface IAiProviderBalanceService
{
    /// <summary>
    /// Fetches (or reuses a short-cached) balance for <paramref name="providerId"/>. Throws a localized
    /// exception when the provider is not configured or the vendor's balance API fails.
    /// </summary>
    ValueTask<AiProviderBalanceDto> GetBalanceAsync(string providerId, CancellationToken cancellationToken = default);
}

/// <summary>
/// DeepSeek-first balance adapter. DeepSeek's official key-authenticated quota surface is a single
/// endpoint, <c>GET {base}/user/balance</c>; other vendors will need their own adapter later. The base
/// URL defaults to DeepSeek's public API so an operator only has to supply a key, and a configured
/// <see cref="AiProviderOptions.Endpoint"/> overrides it.
///
/// A short HybridCache TTL bounds how often the vendor is hit while still reflecting spend; config only
/// changes on redeploy, which clears the cache. The cache key is module-local on purpose — the shared
/// <c>CacheKeys</c> live in protected BuildingBlocks and this key is not cross-module.
/// </summary>
internal sealed class AiProviderBalanceService(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options,
    IAiSecretProtector secretProtector,
    HybridCache cache,
    TimeProvider timeProvider,
    ILogger<AiProviderBalanceService> logger) : IAiProviderBalanceService
{
    /// <summary>Named HttpClient registered with <c>AddHeroResilience</c> in <see cref="AiModule"/>.</summary>
    internal const string ClientName = "AiProviderBalance";

    private const string DeepSeekApiHost = "api.deepseek.com";

    private static readonly HybridCacheEntryOptions BalanceEntryOptions = new()
    {
        Expiration = TimeSpan.FromSeconds(60),
        LocalCacheExpiration = TimeSpan.FromSeconds(60),
    };

    public ValueTask<AiProviderBalanceDto> GetBalanceAsync(string providerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        return cache.GetOrCreateAsync(
            CacheKey(providerId),
            async ct => await FetchBalanceAsync(providerId, ct).ConfigureAwait(false),
            BalanceEntryOptions,
            tags: null,
            cancellationToken);
    }

    private static string CacheKey(string providerId) => $"ai:provider-balance:{providerId}";

    private async ValueTask<AiProviderBalanceDto> FetchBalanceAsync(string providerId, CancellationToken cancellationToken)
    {
        AiOptions settings = options.Value;
        if (!settings.Providers.TryGetValue(providerId, out AiProviderOptions? provider) || provider is null)
        {
            throw new CustomException(
                $"AI provider '{providerId}' is not configured.",
                (IEnumerable<string>?)null,
                HttpStatusCode.BadRequest)
                .Localized<AiResources>("Ai.ProviderNotConfigured", providerId);
        }

        string? apiKey = string.IsNullOrWhiteSpace(provider.ProtectedApiKey)
            ? provider.ApiKey
            : secretProtector.Unprotect(provider.ProtectedApiKey);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new CustomException(
                $"AI provider '{providerId}' has no API key.",
                (IEnumerable<string>?)null,
                HttpStatusCode.BadRequest)
                .Localized<AiResources>("Ai.ProviderNotConfigured", providerId);
        }

        string baseUrl = string.IsNullOrWhiteSpace(provider.Endpoint)
            ? string.Create(CultureInfo.InvariantCulture, $"https://{DeepSeekApiHost}")
            : provider.Endpoint.Trim();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl.TrimEnd('/')}/user/balance");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpClient client = httpClientFactory.CreateClient(ClientName);
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            // Status only — never the key, and the endpoint is platform config, not tenant data.
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning(
                    "The balance request for AI provider {ProviderId} failed with status {StatusCode}",
                    providerId,
                    (int)response.StatusCode);
            }

            throw new CustomException(
                $"The balance request to AI provider '{providerId}' failed.",
                (IEnumerable<string>?)null,
                HttpStatusCode.BadGateway)
                .Localized<AiResources>("Ai.BalanceRequestFailed", providerId);
        }

        DeepSeekBalanceResponse? body = await response.Content
            .ReadFromJsonAsync<DeepSeekBalanceResponse>(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        DeepSeekBalanceInfo? info = body?.BalanceInfos is { Count: > 0 } infos ? infos[0] : null;

        return new AiProviderBalanceDto(
            providerId,
            body?.IsAvailable ?? false,
            info?.Currency ?? string.Empty,
            info?.TotalBalance ?? "0",
            info?.GrantedBalance ?? "0",
            info?.ToppedUpBalance ?? "0",
            timeProvider.GetUtcNow());
    }

    private sealed record DeepSeekBalanceResponse
    {
        [JsonPropertyName("is_available")]
        public bool IsAvailable { get; init; }

        [JsonPropertyName("balance_infos")]
        public List<DeepSeekBalanceInfo> BalanceInfos { get; init; } = [];
    }

    private sealed record DeepSeekBalanceInfo
    {
        [JsonPropertyName("currency")]
        public string Currency { get; init; } = string.Empty;

        [JsonPropertyName("total_balance")]
        public string TotalBalance { get; init; } = "0";

        [JsonPropertyName("granted_balance")]
        public string GrantedBalance { get; init; } = "0";

        [JsonPropertyName("topped_up_balance")]
        public string ToppedUpBalance { get; init; } = "0";
    }
}