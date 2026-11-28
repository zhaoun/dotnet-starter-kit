using Asp.Versioning;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Localization;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Web.Modules;
using FSH.Modules.Ai.Contracts.RuntimeSettings;
using FSH.Modules.Ai.Platform.Data;
using FSH.Modules.Ai.Platform.Features.v1.Ai.SandboxTools;
using FSH.Modules.Ai.Platform.Features.v1.Ai.SandboxMonitoring;
using FSH.Modules.Ai.Platform.Features.v1.Ai.Extensions;
using FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Localization;

[assembly: FshModule(typeof(FSH.Modules.Ai.Platform.AiPlatformModule), 851)]

namespace FSH.Modules.Ai.Platform;

public sealed class AiPlatformModule : IModule
{
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddHeroDbContext<AiPlatformDbContext>(AiPlatformDbContext.MigrationsAssembly);
        builder.Services.AddScoped<IDbInitializer, AiPlatformDbInitializer>();
        builder.Services.AddScoped<AiOperatorSettingsService>();
        builder.Services.AddScoped<IAiRuntimeSettingsProvider>(sp => sp.GetRequiredService<AiOperatorSettingsService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var versionSet = endpoints.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1))
            .ReportApiVersions()
            .Build();

        var group = endpoints.MapGroup("api/v{version:apiVersion}/ai/operator")
            .WithTags("Ai")
            .WithApiVersionSet(versionSet)
            .RequireAuthorization()
            .AddEndpointFilter(async (context, next) =>
            {
                var tenant = context.HttpContext.RequestServices
                    .GetRequiredService<IMultiTenantContextAccessor<AppTenantInfo>>()
                    .MultiTenantContext.TenantInfo;
                if (!string.Equals(tenant?.Id, MultitenancyConstants.Root.Id, StringComparison.OrdinalIgnoreCase))
                {
                    IStringLocalizer<SharedResources> localizer = context.HttpContext.RequestServices
                        .GetRequiredService<IStringLocalizer<SharedResources>>();
                    return Results.Problem(
                        statusCode: StatusCodes.Status403Forbidden,
                        title: localizer["Error.Forbidden"],
                        detail: localizer["Error.ForbiddenAccess"]);
                }

                return await next(context).ConfigureAwait(false);
            });

        group.MapGetAiSandboxMonitoringEndpoint();
        group.MapListAiSandboxInstancesEndpoint();
        group.MapSandboxTools();
        group.MapGetAiOperatorSettingsEndpoint();
        group.MapUpdateAiOperatorSettingsEndpoint();
        group.MapGet();
        group.MapSetEnabled();
    }
}
