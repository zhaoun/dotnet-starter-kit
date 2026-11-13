using System.Net;
using System.Text;
using Ai.Tests.Support;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services;

/// <summary>
/// The balance adapter speaks DeepSeek's <c>/user/balance</c> shape. A stub HttpMessageHandler stands in
/// for the vendor so the mapping, key handling, caching and error paths are exercised without a network.
/// </summary>
public sealed class AiProviderBalanceServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AiSecretProtector _protector = new(new EphemeralDataProtectionProvider());
    private readonly FixedTimeProvider _clock = new(Now);

    private static AiOptions Configured(string? endpoint = null, string? apiKey = "sk-test", string? protectedKey = null) => new()
    {
        Providers =
        {
            ["deepseek"] = new AiProviderOptions { Endpoint = endpoint, ApiKey = apiKey, ProtectedApiKey = protectedKey },
        },
    };

    private static HybridCache CreateCache()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHybridCache();
        return services.BuildServiceProvider().GetRequiredService<HybridCache>();
    }

    private static HttpResponseMessage BalanceResponse(HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(
            """{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"110.00","granted_balance":"10.00","topped_up_balance":"100.00"}]}""",
            Encoding.UTF8,
            "application/json"),
    };

    private AiProviderBalanceService CreateService(AiOptions options, HttpClient client, HybridCache? cache = null)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(AiProviderBalanceService.ClientName).Returns(client);
        return new AiProviderBalanceService(
            factory,
            Options.Create(options),
            _protector,
            cache ?? CreateCache(),
            _clock,
            NullLogger<AiProviderBalanceService>.Instance);
    }

    [Fact]
    public async Task GetBalanceAsync_Should_Map_The_DeepSeek_Response_And_Default_The_Endpoint()
    {
        // Arrange
        using var response = BalanceResponse();
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiProviderBalanceService service = CreateService(Configured(), client);

        // Act
        AiProviderBalanceDto dto = await service.GetBalanceAsync("deepseek", CancellationToken.None);

        // Assert
        dto.ProviderId.ShouldBe("deepseek");
        dto.IsAvailable.ShouldBeTrue();
        dto.Currency.ShouldBe("CNY");
        dto.TotalBalance.ShouldBe("110.00");
        dto.GrantedBalance.ShouldBe("10.00");
        dto.ToppedUpBalance.ShouldBe("100.00");
        dto.RetrievedAtUtc.ShouldBe(Now);
        handler.RequestUri!.ToString().ShouldBe("https://api.deepseek.com/user/balance");
        handler.Authorization.ShouldBe("Bearer sk-test");
    }

    [Fact]
    public async Task GetBalanceAsync_Should_Honor_A_Configured_Endpoint_Override()
    {
        using var response = BalanceResponse();
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiProviderBalanceService service = CreateService(Configured(endpoint: "https://proxy.test/v1"), client);

        await service.GetBalanceAsync("deepseek", CancellationToken.None);

        handler.RequestUri!.ToString().ShouldBe("https://proxy.test/v1/user/balance");
    }

    [Fact]
    public async Task GetBalanceAsync_Should_Unprotect_A_Protected_ApiKey()
    {
        using var response = BalanceResponse();
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiOptions options = Configured(apiKey: null, protectedKey: _protector.Protect("sk-secret"));
        AiProviderBalanceService service = CreateService(options, client);

        await service.GetBalanceAsync("deepseek", CancellationToken.None);

        handler.Authorization.ShouldBe("Bearer sk-secret");
    }

    [Fact]
    public async Task GetBalanceAsync_Should_Throw_Localized_When_The_Provider_Is_Unknown()
    {
        using var response = BalanceResponse();
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiProviderBalanceService service = CreateService(Configured(), client);

        CustomException ex = await Should.ThrowAsync<CustomException>(
            () => service.GetBalanceAsync("ghost", CancellationToken.None).AsTask());

        ex.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ex.MessageKey.ShouldBe("Ai.ProviderNotConfigured");
        ex.ResourceSource.ShouldBe(typeof(AiResources));
        handler.CallCount.ShouldBe(0, "an unknown provider must never reach the network");
    }

    [Fact]
    public async Task GetBalanceAsync_Should_Throw_Localized_When_The_Provider_Has_No_Key()
    {
        using var response = BalanceResponse();
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiProviderBalanceService service = CreateService(Configured(apiKey: null), client);

        CustomException ex = await Should.ThrowAsync<CustomException>(
            () => service.GetBalanceAsync("deepseek", CancellationToken.None).AsTask());

        ex.MessageKey.ShouldBe("Ai.ProviderNotConfigured");
        handler.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task GetBalanceAsync_Should_Throw_BalanceRequestFailed_On_An_Upstream_Error()
    {
        using var response = BalanceResponse(HttpStatusCode.InternalServerError);
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiProviderBalanceService service = CreateService(Configured(), client);

        CustomException ex = await Should.ThrowAsync<CustomException>(
            () => service.GetBalanceAsync("deepseek", CancellationToken.None).AsTask());

        ex.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        ex.MessageKey.ShouldBe("Ai.BalanceRequestFailed");
    }

    [Fact]
    public async Task GetBalanceAsync_Should_Reuse_A_Short_Cached_Response()
    {
        // Arrange — the cache bounds how often the vendor is hit; a second call inside the TTL must not
        // re-send the request.
        using var response = BalanceResponse();
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiProviderBalanceService service = CreateService(Configured(), client);

        // Act
        AiProviderBalanceDto first = await service.GetBalanceAsync("deepseek", CancellationToken.None);
        AiProviderBalanceDto second = await service.GetBalanceAsync("deepseek", CancellationToken.None);

        // Assert
        first.TotalBalance.ShouldBe(second.TotalBalance);
        handler.CallCount.ShouldBe(1);
    }

    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public Uri? RequestUri { get; private set; }
        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(response);
        }
    }
}