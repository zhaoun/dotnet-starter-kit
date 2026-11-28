using Asp.Versioning;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Web.HttpResilience;
using FSH.Framework.Web.Modules;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Services;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Jobs;
using FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;
using FSH.Modules.Ai.Features.v1.Ai.DeleteAiConversation;
using FSH.Modules.Ai.Features.v1.Ai.GetAiConversation;
using FSH.Modules.Ai.Features.v1.Ai.GetAiModels;
using FSH.Modules.Ai.Features.v1.Ai.GetAiPlatformUsage;
using FSH.Modules.Ai.Features.v1.Ai.GetAiProviderBalance;
using FSH.Modules.Ai.Features.v1.Ai.GetAiTenantModels;
using FSH.Modules.Ai.Features.v1.Ai.GetAiUsage;
using FSH.Modules.Ai.Features.v1.Ai.GetAiUserModels;
using FSH.Modules.Ai.Features.v1.Ai.ListAiConversations;
using FSH.Modules.Ai.Features.v1.Ai.ListAiMessages;
using FSH.Modules.Ai.Features.v1.Ai.SendAiAgent;
using FSH.Modules.Ai.Features.v1.Ai.Sandbox;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiTenantModels;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiUserModels;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Agent;
using FSH.Modules.Ai.Services.Agent.Tools;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Monitoring;
using FSH.Modules.Ai.Services.RuntimeSettings;
using Hangfire;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

[assembly: FshModule(typeof(FSH.Modules.Ai.AiModule), 850)]

namespace FSH.Modules.Ai;

/// <summary>
/// AI module: an assistant that reasons over tenant data and can write and run its own scripts to
/// fulfil a request.
///
/// Module Order 850 places it after Chat (800) — the assistant can be surfaced inside channels — and
/// before the private-plane modules (900+), so nothing edition-specific has to wait on it.
///
/// Core plane: this module ships in both the SaaS and the private/on-prem edition. Script execution
/// runs in a third-party sandbox reached over the network rather than in this process, so neither
/// binary carries an execution engine and the private edition has no extra native prerequisite.
/// </summary>
public sealed class AiModule : IModule
{
    /// <summary>
    /// Named rate-limit policy applied to the streaming send endpoint. Tighter than the framework's
    /// global limiter because one turn costs real money; see <see cref="AiOptions.SendRateLimit"/>.
    /// </summary>
    internal const string SendRateLimitPolicy = "ai-send";

    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        PermissionConstants.Register(AiPermissions.All);

        // Shape-only validation, deliberately: this runs in all four hosts including both DbMigrators,
        // and ValidateOnStart fires while the host boots. A deployment with no AI provider must still
        // start, migrate and serve every other module — asking it for AI is what fails, at request
        // time, with a localized AiNotConfiguredException.
        builder.Services.AddOptions<AiOptions>()
            .BindConfiguration(AiOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Bound eagerly (AuditingModule's precedent): a rate-limit partitioner is built once at
        // registration, so it cannot read IOptions<AiOptions> later.
        var limits = builder.Configuration.GetSection(AiOptions.SectionName).Get<AiOptions>() ?? new AiOptions();
        AddSendRateLimit(builder.Services, limits);

        builder.Services.AddHeroDbContext<AiDbContext>();
        builder.Services.AddScoped<IDbInitializer, AiDbInitializer>();
        builder.Services.AddSingleton<IAiSecretProtector, AiSecretProtector>();
        builder.Services.AddScoped<Contracts.RuntimeSettings.IAiRuntimeSettingsProvider, AiOptionsRuntimeSettingsProvider>();
        // Singleton: the factory holds the built-client cache and takes the tenant as an argument, so
        // it has no per-request state. One OpenAIClient pipeline per provider config, not per turn.
        // Registered as itself too, because the agent factory needs the resolved provider (endpoint
        // hash) and not just the client.
        builder.Services.AddSingleton<AiChatClientFactory>();
        builder.Services.AddSingleton<IAiChatClientFactory>(sp => sp.GetRequiredService<AiChatClientFactory>());
        builder.Services.AddScoped<AiModelAccessService>();

        // Agent runtime. The session context is scoped so the endpoint's preflight, the factory and
        // the host-resolved session store all see the same per-request identity.
        builder.Services.AddScoped<AiAgentSessionContext>();
        builder.Services.AddScoped<AiTranscriptWriter>();
        builder.Services.AddScoped<AiChatHistoryProvider>();
        builder.Services.AddScoped<IAiAgentFactory, AiAgentFactory>();
        builder.Services.AddScoped<AiAgentRunPreflight>();
        builder.Services.AddSingleton<FSH.Modules.Ai.Services.Agent.Extensions.AiExtensionCatalog>();
        builder.Services.AddScoped<FSH.Modules.Ai.Services.Agent.Extensions.AiExtensionRuntime>();
        builder.Services.AddScoped<FSH.Modules.Ai.Features.v1.Ai.Extensions.AiExtensionService>();

        // Sandbox: one client, one lease per conversation. Leases outlive the request; the renewal
        // and reaper jobs keep live work warm and release idle work. Registration is unconditional —
        // whether the agent gets file tools is decided by the capability gate in AiAgentFactory.
        builder.Services.AddHttpClient(AiSandboxClient.HttpClientName)
            .AddHeroResilience(builder.Configuration);
        // No resilience pipeline here: a retried command is a script that ran twice, and the standard
        // attempt/total timeouts are shorter than a legitimate command. RunAsync bounds itself with
        // Ai:Sandbox:CommandTimeoutSeconds instead.
        builder.Services.AddHttpClient(AiSandboxClient.ExecutionHttpClientName)
            .ConfigureHttpClient(c => c.Timeout = System.Threading.Timeout.InfiniteTimeSpan);
        builder.Services.AddScoped<AiSandboxClient>();
        builder.Services.AddScoped<IAiSandboxToolManager, AiSandboxToolManager>();
        builder.Services.AddScoped<IAgsSandboxToolGateway, AgsSandboxToolGateway>();
        builder.Services.AddScoped<AiSandboxCapabilityProbe>();
        builder.Services.AddScoped<AiSandboxLeaseStore>();
        builder.Services.AddSingleton<IAiSandboxDeploymentIdentity, AiSandboxDeploymentIdentity>();
        builder.Services.AddSingleton<IAiSandboxMonitoringStore, AiSandboxMonitoringStore>();
        builder.Services.AddSingleton<IAiSandboxJobHeartbeatRecorder, AiSandboxJobHeartbeatRecorder>();
        builder.Services.AddScoped<AiSandboxMonitoringCollector>();
        if (string.Equals(limits.Sandbox.Backend?.Trim(), AiSandboxOptions.AgsxBackend, StringComparison.OrdinalIgnoreCase))
        {
            builder.Services.AddScoped<IAiSandboxInventory, AgsSandboxInventory>();
        }

        // The management plane is vendor-specific; the data plane is E2B-shaped for everyone. Which
        // lifecycle the lease uses follows the configured backend, decided once per request.
        builder.Services.AddScoped<FSH.Modules.Ai.Services.Sandboxes.Lifecycle.IAiSandboxClientFactory,
            FSH.Modules.Ai.Services.Sandboxes.Lifecycle.AgsClientFactory>();
        builder.Services.AddScoped<FSH.Modules.Ai.Services.Sandboxes.Lifecycle.IAiSandboxLifecycle>(sp =>
        {
            var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>().Value.Sandbox;
            return string.Equals(
                settings.Backend?.Trim(),
                AiSandboxOptions.AgsxBackend,
                StringComparison.OrdinalIgnoreCase)
                ? new FSH.Modules.Ai.Services.Sandboxes.Lifecycle.AgsSandboxLifecycle(
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>(),
                    sp.GetRequiredService<FSH.Modules.Ai.Services.Sandboxes.Lifecycle.IAiSandboxClientFactory>())
                : new FSH.Modules.Ai.Services.Sandboxes.Lifecycle.SandboxLifecycle(
                    sp.GetRequiredService<AiSandboxClient>());
        });
        builder.Services.AddScoped<AgentTools>();
        builder.Services.AddScoped<AgentIsolationKeyProvider, AiAgentIsolationKeyProvider>();
        builder.Services.AddAGUIServer();
#pragma warning disable MAAI001 // AgentSessionStore is experimental; scoped to this registration.
        builder.Services.AddKeyedScoped<AgentSessionStore>(
            AiAgentFactory.AgentName,
            (sp, _) => new AiAgentSessionStore(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<IMultiTenantContextAccessor<AppTenantInfo>>(),
                sp.GetRequiredService<AiAgentSessionContext>()));
#pragma warning restore MAAI001

        // Operator monitoring: a named outbound client for vendor balance APIs. Resilience is fine here
        // — this is an ordinary GET, unlike the streaming chat path which must not retry. The balance
        // adapter is a singleton like the factory: it holds no per-request state and caches briefly.
        builder.Services.AddHttpClient(AiProviderBalanceService.ClientName)
            .AddHeroResilience(builder.Configuration);
        builder.Services.AddSingleton<IAiProviderBalanceService, AiProviderBalanceService>();

        builder.Services.AddHealthChecks()
            .AddDbContextCheck<AiDbContext>(
                name: "db:ai",
                failureStatus: HealthStatus.Unhealthy);
    }

    /// <summary>
    /// Buffers the agent request body before the pipeline reaches the endpoint. The AG-UI host's own
    /// endpoint filter drains the body, and it runs before any filter we add — so without this the
    /// preflight sees an empty stream and cannot read the thread id or the approval answers.
    /// Middleware runs ahead of endpoint filters, which is the only place left to do it.
    /// </summary>
    public void ConfigureMiddleware(IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Use(async (context, next) =>
        {
            if (context.Request.Path.Value?.EndsWith("/ai/agent", StringComparison.Ordinal) == true)
            {
                context.Request.EnableBuffering();
            }

            await next(context).ConfigureAwait(false);
        });
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var versionSet = endpoints.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1))
            .ReportApiVersions()
            .Build();

        var group = endpoints
            .MapGroup("api/v{version:apiVersion}/ai")
            .WithTags("Ai")
            .WithApiVersionSet(versionSet)
            .RequireAuthorization();

        // Literal routes register before the catch-all `{conversationId:guid}` so they win — minimal
        // APIs match the first compatible pattern, so order matters.
        group.MapCreateAiConversationEndpoint();
        group.MapListAiConversationsEndpoint();
        group.MapGetAiUsageEndpoint();
        group.MapGetAiModelsEndpoint();
        group.MapGetAiPlatformUsageEndpoint();
        group.MapGetAiProviderBalanceEndpoint();
        group.MapGetAiTenantModelsEndpoint();
        group.MapUpdateAiTenantModelsEndpoint();
        group.MapGetAiUserModelsEndpoint();
        group.MapUpdateAiUserModelsEndpoint();
        group.MapListAiMessagesEndpoint();
        group.MapSendAiAgentEndpoint();
        group.MapGetAiSandboxStatusEndpoint();
        group.MapCreateAiSandboxProbeEndpoint();
        group.MapUpdateAiConversationEndpoint();
        group.MapSetAiConversationApprovalModeEndpoint();
        group.MapGetAiConversationEndpoint();
        group.MapDeleteAiConversationEndpoint();

        // Null-guarded: the private host's --dump-endpoints inspection replaces the scheduler with a
        // no-op, and the DbMigrators run without jobs. No Queue is set — the worker only polls the
        // queues hardcoded in BuildingBlocks/Jobs, so any other name would never be picked up.
        var jobManager = endpoints.ServiceProvider.GetService<IRecurringJobManager>();
        jobManager?.AddOrUpdate<ClearStaleAgentSessionsJob>(
            "ai-clear-stale-sessions",
            j => j.RunAsync(CancellationToken.None),
            "15 3 * * *",
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });

        // Renewal is the heartbeat that keeps a long run's workspace alive; the reaper is the
        // backstop for whatever renewal missed. With the template's five-minute minimum timeout both
        // run every minute so an idle lease is parked before the vendor reclaims it.
        jobManager?.AddOrUpdate<SandboxRenewalJob>(
            "ai-sandbox-renewal",
            j => j.RunAsync(CancellationToken.None),
            "* * * * *",
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });

        // Every minute, matching renewal: an idle conversation must stop billing within minutes,
        // not whenever the hourly sweep happens to run.
        jobManager?.AddOrUpdate<SandboxReaperJob>(
            "ai-sandbox-reaper",
            j => j.RunAsync(CancellationToken.None),
            "* * * * *",
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });

        jobManager?.AddOrUpdate<SandboxMonitoringJob>(
            "ai-sandbox-monitoring",
            j => j.RunAsync(CancellationToken.None),
            "*/2 * * * *",
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
    }

    /// <summary>
    /// Registers the send policy, partitioned per user (falling back to IP, mirroring the framework's
    /// own auth policy). Additive: <c>AddRateLimiter</c> configures the shared <c>RateLimiterOptions</c>,
    /// so this coexists with the global tenant → user → IP limiter registered by <c>UseHeroCore</c>.
    /// The limiter runs before the endpoint, so it is safe on the streaming route — it rejects with a
    /// 429 without ever touching the response body.
    /// </summary>
    private static void AddSendRateLimit(IServiceCollection services, AiOptions limits)
    {
        var policy = limits.SendRateLimit;
        services.AddRateLimiter(options => options.AddPolicy<string>(SendRateLimitPolicy, context =>
        {
            string? userId = context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            string partition = string.IsNullOrWhiteSpace(userId)
                ? $"ip:{context.Connection.RemoteIpAddress}"
                : $"user:{userId}";

            return RateLimitPartition.GetFixedWindowLimiter(partition, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                Window = TimeSpan.FromSeconds(policy.WindowSeconds),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = policy.QueueLimit,
            });
        }));
    }
}
