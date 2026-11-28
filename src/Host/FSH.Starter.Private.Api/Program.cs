using FSH.Framework.Eventing;
using FSH.Framework.Web;
using FSH.Framework.Web.Modules;
using FSH.Modules.Identity.Authorization;
using FSH.Modules.Identity.Contracts.v1.Tokens.TokenGeneration;
using FSH.Modules.Identity.Features.v1.Tokens.TokenGeneration;
using FSH.Modules.Multitenancy;
using FSH.Modules.Multitenancy.Contracts.v1.GetTenantStatus;
using FSH.Modules.Multitenancy.Features.v1.GetTenantStatus;
using FSH.Modules.Private.Licensing;
using FSH.Starter.Private.Api;
using System.Reflection;
using System.Text.Json.Serialization;

// PRIVATE / on-prem composition root.
//
// What makes this a separate artifact rather than a configuration of the SaaS binary: the SaaS-only
// assemblies (Modules.Billing*, Modules.Multitenancy.Management, Modules.Identity.Management,
// Modules.Notifications.Platform, FSH.Platform.Migrations.PostgreSQL) are not referenced by this project
// at all. No conditional compilation, no runtime edition flag, no dormant platform code in the shipped binaries — the edition
// difference is which assemblies are here, plus the two explicit registration lists below.

var builder = WebApplication.CreateBuilder(args);

var dumpEndpoints = Array.IndexOf(args, "--dump-endpoints") >= 0;

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

if (builder.Environment.IsProduction() && !dumpEndpoints)
{
    static void Require(IConfiguration config, string key)
    {
        if (string.IsNullOrWhiteSpace(config[key]))
        {
            throw new InvalidOperationException($"Missing required configuration '{key}' in Production.");
        }
    }

    var config = builder.Configuration;
    Require(config, "DatabaseOptions:ConnectionString");
    Require(config, "JwtOptions:SigningKey");
    Require(config, "PrivateOptions:DataDirectory");

    if (!string.Equals(config["Storage:Provider"], "s3", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Storage:Provider must be 's3' in Production; local storage is development-only.");
    }

    Require(config, "Storage:S3:Bucket");
    Require(config, "Storage:S3:PresignServiceUrl");
    Require(config, "PrivateOptions:TenantIdentifier");

    // CachingOptions:Redis is deliberately not required: a single-node private installation runs on the
    // in-process HybridCache tier, and demanding Redis here would push customers into infra this edition
    // does not need.
    if (!Uri.TryCreate(config["FrontendOptions:DefaultOrigin"], UriKind.Absolute, out Uri? defaultOrigin)
        || (defaultOrigin.Scheme != Uri.UriSchemeHttp && defaultOrigin.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException(
            "Missing required configuration 'FrontendOptions:DefaultOrigin' in Production: set it to the private dashboard URL, e.g. \"https://app.example.com\".");
    }
}

builder.Services.AddMediator(o =>
{
    o.ServiceLifetime = ServiceLifetime.Scoped;
    o.Assemblies = [
        typeof(GenerateTokenCommand),
        typeof(GenerateTokenCommandHandler),
        typeof(GetTenantStatusQuery),
        typeof(GetTenantStatusQueryHandler),
        typeof(FSH.Modules.Auditing.Contracts.AuditEnvelope),
        typeof(FSH.Modules.Auditing.Persistence.AuditDbContext),
        typeof(FSH.Modules.Webhooks.Contracts.v1.CreateWebhookSubscription.CreateWebhookSubscriptionCommand),
        typeof(FSH.Modules.Webhooks.WebhooksModule),
        typeof(FSH.Modules.Catalog.Contracts.CatalogContractsMarker),
        typeof(FSH.Modules.Catalog.CatalogModule),
        typeof(FSH.Modules.Tickets.Contracts.TicketsContractsMarker),
        typeof(FSH.Modules.Tickets.TicketsModule),
        typeof(FSH.Modules.Files.Contracts.v1.Commands.RequestUploadUrlCommand),
        typeof(FSH.Modules.Files.FilesModule),
        typeof(FSH.Modules.Chat.Contracts.v1.Commands.CreateChannelCommand),
        typeof(FSH.Modules.Chat.ChatModule),
        typeof(FSH.Modules.Ai.Contracts.AiContractsMarker),
        typeof(FSH.Modules.Ai.AiModule),
        typeof(FSH.Modules.Notifications.Contracts.v1.Commands.MarkNotificationReadCommand),
        typeof(FSH.Modules.Notifications.NotificationsModule),
        typeof(FSH.Modules.Private.Licensing.Contracts.LicensingContractsMarker),
        typeof(LicensingModule),
        typeof(FSH.Modules.Private.Owner.Contracts.OwnerContractsMarker),
        typeof(FSH.Modules.Private.Owner.OwnerModule)];
});

// Never leave this empty: ModuleLoader falls back to AppDomain.CurrentDomain.GetAssemblies() when it
// receives none, which would pick up anything that happened to be loaded into the process.
var moduleAssemblies = new Assembly[]
{
    typeof(FSH.Modules.Identity.IdentityModule).Assembly,
    typeof(MultitenancyModule).Assembly,
    typeof(FSH.Modules.Auditing.AuditingModule).Assembly,
    typeof(FSH.Modules.Files.FilesModule).Assembly,
    typeof(FSH.Modules.Webhooks.WebhooksModule).Assembly,
    typeof(FSH.Modules.Catalog.CatalogModule).Assembly,
    typeof(FSH.Modules.Tickets.TicketsModule).Assembly,
    typeof(FSH.Modules.Chat.ChatModule).Assembly,
    typeof(FSH.Modules.Ai.AiModule).Assembly,
    typeof(FSH.Modules.Notifications.NotificationsModule).Assembly,
    typeof(LicensingModule).Assembly,
    typeof(FSH.Modules.Private.Owner.OwnerModule).Assembly,
};

// Owner/User seeding instead of the SaaS root/Admin/Basic set. Nothing in the modules picks an edition
// policy for itself: the host names it, and the other policy type is simply never registered here.
builder.Services.AddScoped<IIdentitySeedPolicy, PrivateIdentitySeedPolicy>();

// No per-edition feature flags on core capabilities: SSE, realtime and jobs are the same features the
// SaaS host runs, configured the same way. The platform-only jobs live in assemblies this host does not
// reference, so enabling Hangfire here cannot resurrect them.
builder.AddHeroCore(o =>
{
    o.EnableCaching = true;
    o.EnableMailing = true;
    o.EnableJobs = true;
    o.EnableSse = true;
    o.EnableRealtime = true;

    // Quotas stay enabled because Files handlers take IQuotaService: the dependency is core, not
    // SaaS-only, and turning the plane off would leave the graph unresolvable. Whether quota *enforcement*
    // is on is QuotaOptions:Enabled — configuration, not an edition switch.
    o.EnableQuotas = true;
});

if (dumpEndpoints)
{
    InspectionJobRegistration.Apply(builder.Services);
}

builder.Services.AddEventingCore(builder.Configuration);

if (dumpEndpoints)
{
    // Endpoints materialise when routing starts, so the inspection run has to start the host — which
    // means dropping the hosted services that would need a database or a queue (Hangfire server, session
    // cleanup, outbox dispatcher, permission sync). The same strip the SaaS DbMigrator performs, for the
    // same reason: startup validators stay, background work does not.
    foreach (var descriptor in builder.Services
        .Where(d => d.ServiceType == typeof(IHostedService)
            && typeof(BackgroundService).IsAssignableFrom(d.ImplementationType))
        .ToList())
    {
        builder.Services.Remove(descriptor);
    }
}

builder.AddModules(moduleAssemblies);

using var app = builder.Build();

app.UseHeroMultiTenantDatabases();
app.UseHeroCore(p =>
{
    p.MapModules = true;
    p.ServeStaticFiles = true;
    p.UseQuotas = true;
    p.MapSseEndpoints = true;
    p.MapRealtime = true;
});

app.MapGet("/", () => Results.Ok(new { message = "fsh private api" }))
   .WithTags("PlayGround")
   .AllowAnonymous();

if (dumpEndpoints)
{
    // Routing materialises the endpoint list on start; listening is not needed and does not happen
    // (Kestrel only binds on RunAsync/StartAsync of the server — StartAsync does bind, so the dump binds
    // and immediately shuts down; nothing is expected to connect).
    await app.StartAsync().ConfigureAwait(false);
    try
    {
        return EndpointSnapshot.Write(app, moduleAssemblies);
    }
    finally
    {
        try
        {
            await app.StopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // net11 propagates hosted-service stop failures; Hangfire's stop race must not corrupt the dump exit code.
        }
    }
}

await app.RunAsync();

return 0;
