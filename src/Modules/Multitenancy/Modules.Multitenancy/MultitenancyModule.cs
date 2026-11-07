using Asp.Versioning;
using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using Finbuckle.MultiTenant.AspNetCore.Extensions;
using Finbuckle.MultiTenant.EntityFrameworkCore.Stores;
using Finbuckle.MultiTenant.Extensions;
using Finbuckle.MultiTenant.Stores;
using FSH.Framework.Eventing.Abstractions;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Web.Modules;
using FSH.Modules.Multitenancy.Contracts;
using FSH.Modules.Multitenancy.Data;
using FSH.Modules.Multitenancy.Features.v1.GetMyTenantStatus;
using FSH.Modules.Multitenancy.Features.v1.GetTenantMigrations;
using FSH.Modules.Multitenancy.Features.v1.GetTenantStatus;
using FSH.Modules.Multitenancy.Features.v1.GetTenantTheme;
using FSH.Modules.Multitenancy.Features.v1.ResetTenantTheme;
using FSH.Modules.Multitenancy.Features.v1.UpdateTenantTheme;
using FSH.Modules.Multitenancy.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Multitenancy;

/// <summary>
/// CORE plane of the Multitenancy bounded context: the tenant catalog every edition needs — storage,
/// theming, status reads, and the per-tenant migrate/seed drive behind the DbMigrator. The SaaS vendor
/// control plane (create / activate / renew / validity override, the operator tenant list, provisioning,
/// the expiry scan, the root-operator header override and the deactivated/expiry guard) lives in
/// <c>Modules.Multitenancy.Management</c> (<c>MultitenancyManagementModule</c>, order 201) — a separate
/// assembly a private/on-prem host simply does not ship.
/// </summary>
public sealed class MultitenancyModule : IModule
{
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        FSH.Framework.Shared.Constants.PermissionConstants.Register(
            FSH.Modules.Multitenancy.Contracts.Authorization.MultitenancyPermissions.Core);

        // Bound here because core owns the expiry math (TenantQueryService.GetStatusAsync). The
        // Management module reads the plan/term knobs off the same binding — section stays "Billing".
        builder.Services.Configure<TenantValidityOptions>(
            builder.Configuration.GetSection(TenantValidityOptions.SectionName));

        builder.Services.AddScoped<ITenantQueryService, TenantQueryService>();
        builder.Services.AddScoped<ITenantDatabaseService, TenantDatabaseService>();
        builder.Services.AddScoped<ITenantThemeService, TenantThemeService>();
        builder.Services.AddTransient<IConnectionStringValidator, ConnectionStringValidator>();

        // Singleton — the buffer survives the request scope that calls Store(...)
        // so the background Hangfire-scheduled seed scope can still TryConsume(...).
        builder.Services.AddSingleton<
            FSH.Framework.Shared.Multitenancy.ITenantInitialPasswordBuffer,
            Services.TenantInitialPasswordBuffer>();

        builder.Services.AddHeroDbContext<TenantDbContext>();

        // Replace (not Add) the no-op event tenant scope with a Finbuckle-backed one so background
        // event dispatch establishes the tenant before tenant-filtered handler DbContexts are built.
        builder.Services.Replace(
            ServiceDescriptor.Singleton<IEventTenantScope, FinbuckleEventTenantScope>());

        // Same idea one level up: the outbox dispatcher must visit every database that can hold
        // outbox rows. Without these, a tenant with a dedicated connection string writes rows the
        // dispatcher never polls. Scoped provider — IMultiTenantStore is scoped.
        builder.Services.Replace(
            ServiceDescriptor.Singleton<IEventingDrainScope, FinbuckleEventingDrainScope>());
        builder.Services.Replace(
            ServiceDescriptor.Scoped<IEventingDrainTargetProvider, TenantStoreDrainTargetProvider>());

        builder.Services
            .AddMultiTenant<AppTenantInfo>(options =>
            {
                options.Events.OnTenantResolveCompleted = async context =>
                {
                    if (context.MultiTenantContext.StoreInfo is null) return;
                    if (context.MultiTenantContext.StoreInfo.StoreType != typeof(DistributedCacheStore<AppTenantInfo>))
                    {
                        var sp = ((HttpContext)context.Context).RequestServices;
                        var distributedStore = sp
                            .GetRequiredService<IEnumerable<IMultiTenantStore<AppTenantInfo>>>()
                            .FirstOrDefault(s => s.GetType() == typeof(DistributedCacheStore<AppTenantInfo>));

                        await distributedStore!.AddAsync(context.MultiTenantContext.TenantInfo!);
                    }
                    await Task.CompletedTask;
                };
            })
            // ── Strategy chain — first non-null identifier wins (registration order) ──
            // ClaimStrategy authenticates on its own: UseMultiTenant() runs before UseAuthentication(), so Finbuckle
            // runs the default scheme's handler itself. An authenticated caller resolves to its tenant claim and a
            // `tenant` header cannot move it; the header decides only for anonymous requests (login, refresh).
            // The root-operator override is post-auth middleware in MultitenancyManagementModule.
            .WithClaimStrategy(ClaimConstants.Tenant)
            .WithHeaderStrategy(MultitenancyConstants.Identifier)
            .WithDelegateStrategy(async context =>
            {
                if (context is not HttpContext httpContext) return null;

                if (!httpContext.Request.Query.TryGetValue("tenant", out var tenantIdentifier) ||
                    string.IsNullOrEmpty(tenantIdentifier))
                    return null;

                return await Task.FromResult(tenantIdentifier.ToString());
            })
            .WithDistributedCacheStore(TimeSpan.FromMinutes(60))
            .WithStore<EFCoreStore<TenantDbContext, AppTenantInfo>>(ServiceLifetime.Scoped);

        builder.Services.AddHealthChecks()
            .AddDbContextCheck<TenantDbContext>(
                name: "db:multitenancy",
                failureStatus: HealthStatus.Unhealthy)
            .AddCheck<TenantMigrationsHealthCheck>(
                name: "db:tenants-migrations",
                failureStatus: HealthStatus.Unhealthy);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var versionSet = endpoints.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1))
            .ReportApiVersions()
            .Build();

        // Core routes only — the lifecycle/provisioning routes on this same group prefix are mapped by
        // MultitenancyManagementModule, and routing merges the two groups.
        var group = endpoints.MapGroup("api/v{version:apiVersion}/tenants")
            .WithTags("Tenants")
            .WithApiVersionSet(versionSet);
        GetTenantStatusEndpoint.Map(group);
        GetMyTenantStatusEndpoint.Map(group);
        TenantMigrationsEndpoint.Map(group);

        // Theme endpoints
        GetTenantThemeEndpoint.Map(group);
        UpdateTenantThemeEndpoint.Map(group);
        ResetTenantThemeEndpoint.Map(group);
    }
}