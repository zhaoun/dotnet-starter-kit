using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Eventing;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Web;
using FSH.Framework.Web.Modules;
using FSH.Modules.Identity.Contracts.v1.Tokens.TokenGeneration;
using FSH.Modules.Identity.Features.v1.Tokens.TokenGeneration;
using FSH.Modules.Multitenancy.Contracts;
using FSH.Modules.Multitenancy.Contracts.v1.GetTenantStatus;
using FSH.Modules.Multitenancy.Data;
using FSH.Modules.Multitenancy.Features.v1.GetTenantStatus;
using FSH.Starter.Private.DbMigrator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Reflection;

// FSH Private DbMigrator — the private edition's installer.
// Verbs: apply (default) | list-pending | seed.   Flags: --tenant <id> --owner-email <addr> --owner-password <pwd> --catalog-only
// No `seed-demo`: a customer box must never receive sample tenants or sample content.

var cli = PrivateMigratorCommand.Parse(args);
if (cli.HelpRequested)
{
    await Console.Out.WriteLineAsync(PrivateMigratorCommand.HelpText).ConfigureAwait(false);
    return 0;
}

var builder = Host.CreateApplicationBuilder(args);

// Same reasoning as the SaaS migrator: this reduced graph never invokes the handlers whose optional
// dependencies the build-time validator would walk.
builder.ConfigureContainer(new DefaultServiceProviderFactory(
    new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = false }));

builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true);
builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, $"appsettings.{builder.Environment.EnvironmentName}.json"), optional: true);
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(args);

if (string.IsNullOrWhiteSpace(builder.Configuration["JwtOptions:SigningKey"]))
{
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["JwtOptions:SigningKey"] = "fsh-private-migrator-placeholder-never-mints-tokens-32plus",
        ["JwtOptions:Issuer"] = builder.Configuration["JwtOptions:Issuer"] ?? "fsh.private.local",
        ["JwtOptions:Audience"] = builder.Configuration["JwtOptions:Audience"] ?? "fsh.clients",
    });
}

if (string.IsNullOrWhiteSpace(builder.Configuration["DatabaseOptions:ConnectionString"]))
{
    await Console.Error.WriteLineAsync(
        "[private-migrator] FAILED: DatabaseOptions:ConnectionString is empty — refusing to run against an unconfigured target.")
        .ConfigureAwait(false);
    return 1;
}

// The Owner bootstrap password arrives as a CLI argument and is handed to the identity seeder through
// the configuration key it already reads. Passing it as an argument rather than storing it keeps the
// secret out of the install record; re-running `apply` without it falls back to Seed:DefaultAdminPassword.
if (!string.IsNullOrWhiteSpace(cli.OwnerPassword))
{
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Seed:DefaultAdminPassword"] = cli.OwnerPassword,
    });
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
        typeof(FSH.Modules.Private.Licensing.LicensingModule),
        typeof(FSH.Modules.Private.Owner.Contracts.OwnerContractsMarker),
        typeof(FSH.Modules.Private.Owner.OwnerModule),
    ];
});

// Explicit, and never empty: ModuleLoader falls back to every assembly in the AppDomain when handed none.
var moduleAssemblies = new Assembly[]
{
    typeof(FSH.Modules.Identity.IdentityModule).Assembly,
    typeof(FSH.Modules.Multitenancy.MultitenancyModule).Assembly,
    typeof(FSH.Modules.Auditing.AuditingModule).Assembly,
    typeof(FSH.Modules.Files.FilesModule).Assembly,
    typeof(FSH.Modules.Webhooks.WebhooksModule).Assembly,
    typeof(FSH.Modules.Catalog.CatalogModule).Assembly,
    typeof(FSH.Modules.Tickets.TicketsModule).Assembly,
    typeof(FSH.Modules.Chat.ChatModule).Assembly,
    typeof(FSH.Modules.Ai.AiModule).Assembly,
    typeof(FSH.Modules.Notifications.NotificationsModule).Assembly,
    typeof(FSH.Modules.Private.Licensing.LicensingModule).Assembly,
    typeof(FSH.Modules.Private.Owner.OwnerModule).Assembly,
};

// Owner/User seeding — the private edition's role shape, named by this host rather than chosen by a
// module at runtime.
builder.Services.AddScoped<FSH.Modules.Identity.Authorization.IIdentitySeedPolicy, FSH.Modules.Identity.Authorization.PrivateIdentitySeedPolicy>();

builder.AddHeroCore(o =>
{
    o.EnableOpenTelemetry = false;
    o.EnableCors = false;
    o.EnableOpenApi = false;
    o.EnableJobs = false;
    o.EnableMailing = false;
    o.EnableSse = false;
    o.EnableRealtime = false;
    o.EnableQuotas = false;
    o.EnableFeatureFlags = false;
    o.EnableIdempotency = false;
    o.EnableCaching = true;
});

builder.Services.AddEventingCore(builder.Configuration);
builder.AddModules(moduleAssemblies);

// Background services would poll tables that Step 1/2 have not created yet; the SaaS migrator strips
// them for the same reason. Startup validators stay so option validation still runs.
foreach (var descriptor in builder.Services
    .Where(d => d.ServiceType == typeof(IHostedService)
        && (typeof(BackgroundService).IsAssignableFrom(d.ImplementationType)
            || d.ImplementationType?.Name == "TenantStoreInitializerHostedService"))
    .ToList())
{
    builder.Services.Remove(descriptor);
}

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILogger<Program>>();

await host.StartAsync().ConfigureAwait(false);

try
{
    var scopeFactory = host.Services.GetRequiredService<IServiceScopeFactory>();

    await Console.Out.WriteLineAsync("[private-migrator] waiting for postgres…").ConfigureAwait(false);
    await PrivateInstallLock.WaitForDatabaseAsync(scopeFactory, logger, CancellationToken.None).ConfigureAwait(false);

    await using var installLock = await PrivateInstallLock
        .AcquireAsync(scopeFactory, logger, CancellationToken.None).ConfigureAwait(false);

    var privateOptions = host.Services.GetRequiredService<IOptions<FSH.Modules.Private.Licensing.PrivateOptions>>().Value;
    var tenantId = string.IsNullOrWhiteSpace(cli.Tenant) ? privateOptions.TenantIdentifier : cli.Tenant;
    var ownerEmail = cli.OwnerEmail ?? privateOptions.OwnerEmail
        ?? throw new InvalidOperationException(
            "No owner e-mail: pass --owner-email, set PrivateOptions:OwnerEmail, or set it in configuration.");

    // ── Step 1 — schema head for the catalog + the single fixed tenant row ──
    using (var scope = scopeFactory.CreateScope())
    {
        var tenantDb = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var pending = (await tenantDb.Database.GetPendingMigrationsAsync(CancellationToken.None)
            .ConfigureAwait(false)).ToList();

        if (cli.Verb == "list-pending")
        {
            await Console.Out.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"[tenant-catalog] {pending.Count} pending migration(s)")).ConfigureAwait(false);
            foreach (var name in pending)
            {
                await Console.Out.WriteLineAsync($"  · {name}").ConfigureAwait(false);
            }
        }
        else if (pending.Count > 0)
        {
            await Console.Out.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"[tenant-catalog] applying {pending.Count} core migration(s)…")).ConfigureAwait(false);
            await tenantDb.Database.MigrateAsync(CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            await Console.Out.WriteLineAsync("[tenant-catalog] already at head").ConfigureAwait(false);
        }

        // One ordinary tenant, upserted. There is no root tenant and no tenant administration: the row
        // exists because tenant_id and the Finbuckle store are how the schema is shaped, and the future
        // multi-organisation path needs it to still be there. ValidUpto is set 50 years out so the
        // column stays meaningful without any expiry job running (that middleware lives in the platform
        // assembly this build does not contain).
        var existing = await tenantDb.TenantInfo.FindAsync([tenantId], CancellationToken.None)
            .ConfigureAwait(false);
        if (existing is null && cli.Verb != "list-pending")
        {
            var fixedTenant = new AppTenantInfo(tenantId, tenantId, connectionString: string.Empty, ownerEmail, issuer: null);
            fixedTenant.SetValidity(TimeProvider.System.GetUtcNow().UtcDateTime.AddYears(50));
            await tenantDb.TenantInfo.AddAsync(fixedTenant, CancellationToken.None).ConfigureAwait(false);
            await tenantDb.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await Console.Out.WriteLineAsync($"[tenant-catalog] created fixed tenant '{tenantId}'").ConfigureAwait(false);
        }
    }

    if (cli.CatalogOnly || cli.Verb == "list-pending")
    {
        await Console.Out.WriteLineAsync("[private-migrator] finished (catalog scope only).").ConfigureAwait(false);
        return 0;
    }

    // ── Step 2 — per-tenant core migrations + seed, through the same Finbuckle-scoped path as the API ──
    var tenantStore = host.Services.GetRequiredService<IMultiTenantStore<AppTenantInfo>>();
    var tenantDatabase = host.Services.GetRequiredService<ITenantDatabaseService>();
    var tenant = await tenantStore.GetAsync(tenantId).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"Tenant '{tenantId}' is missing from the catalog — re-run without --tenant.");

    if (cli.Verb == "seed")
    {
        await Console.Out.WriteLineAsync($"[{tenantId}] seeding…").ConfigureAwait(false);
        await tenantDatabase.SeedTenantAsync(tenant, CancellationToken.None).ConfigureAwait(false);
    }
    else
    {
        await Console.Out.WriteLineAsync($"[{tenantId}] applying core migrations…").ConfigureAwait(false);
        await tenantDatabase.MigrateTenantAsync(tenant, CancellationToken.None).ConfigureAwait(false);

        await Console.Out.WriteLineAsync($"[{tenantId}] seeding roles/groups/owner…").ConfigureAwait(false);
        await tenantDatabase.SeedTenantAsync(tenant, CancellationToken.None).ConfigureAwait(false);
    }

    await Console.Out.WriteLineAsync("[private-migrator] finished successfully.").ConfigureAwait(false);
    await Console.Out.WriteLineAsync(
        $"[private-migrator] the bootstrap owner account is OWNER.{tenantId.ToUpperInvariant()} with the owner e-mail above.")
        .ConfigureAwait(false);
    return 0;
}
#pragma warning disable CA1031 // Top-level Main converts any failure into exit code 1 for the installer.
catch (Exception ex)
#pragma warning restore CA1031
{
    logger.LogError(ex, "Private DbMigrator failed");
    await Console.Error.WriteLineAsync($"[private-migrator] FAILED: {ex.GetType().Name}: {ex.Message}")
        .ConfigureAwait(false);
    return 1;
}
finally
{
    await host.StopAsync().ConfigureAwait(false);
}
