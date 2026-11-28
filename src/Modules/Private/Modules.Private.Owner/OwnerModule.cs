using Asp.Versioning;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Web.Modules;
using FSH.Modules.Private.Owner.Contracts.Authorization;
using FSH.Modules.Private.Owner.Features.v1.AiExtensions;
using FSH.Modules.Private.Owner.Features.v1.GetBackupPlan;
using FSH.Modules.Private.Owner.Features.v1.GetDeploymentInfo;
using FSH.Modules.Private.Owner.Features.v1.GetSandboxMonitoring;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FSH.Modules.Private.Owner;

/// <summary>
/// The private/on-prem Owner console's read-only surface: what this installation is
/// (<c>GET api/v1/system/deployment</c>), how to back it up and bring it back
/// (<c>GET api/v1/system/backup-plan</c>), and its local sandbox health and inventory
/// (<c>GET api/v1/system/sandbox</c>).
///
/// <para>
/// Everything the console needs beyond that already exists elsewhere and is NOT re-exposed here:
/// users, roles, groups, sessions and audit trails come from the core Identity and Auditing endpoints,
/// branding from the core tenant-theme endpoints, readiness from <c>/health/ready</c> (whose
/// <c>TenantMigrationsHealthCheck</c> is what tells an operator that the schema is behind the build), and
/// the license from <c>api/v1/licensing</c>. Duplicating any of those would create a second place for the
/// same rule to drift.
/// </para>
///
/// <para>
/// Editing SMTP / object-storage settings from the browser is deliberately not implemented: it would mean
/// writing those secrets to a file on the customer's disk, which is a weaker store than the environment
/// and secret-manager paths the deployment already has. This surface reports the effective values with
/// credentials masked, and changing them stays a configuration act.
/// </para>
/// </summary>
public sealed class OwnerModule : IModule
{
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        PermissionConstants.Register(OwnerPermissions.All);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var versionSet = endpoints.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1))
            .ReportApiVersions()
            .Build();

        var group = endpoints.MapGroup("api/v{version:apiVersion}/system")
            .WithTags("System")
            .WithApiVersionSet(versionSet)
            .RequireAuthorization();

        GetDeploymentInfoEndpoint.Map(group);
        GetBackupPlanEndpoint.Map(group);
        GetSandboxMonitoringEndpoint.Map(group);
        ListSandboxInstancesEndpoint.Map(group);
        GetAiExtensionsEndpoint.Map(group);
        GetAiExtensionsEndpoint.MapSetEnabled(group);
    }
}
