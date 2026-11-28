using Asp.Versioning;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Web.Modules;
using FSH.Modules.Identity.Contracts.Authorization;
using FSH.Modules.Identity.Contracts.Services;
using FSH.Modules.Identity.Features.v1.Impersonation.EndImpersonation;
using FSH.Modules.Identity.Features.v1.Impersonation.GetImpersonationGrants;
using FSH.Modules.Identity.Features.v1.Impersonation.RevokeImpersonationGrant;
using FSH.Modules.Identity.Features.v1.Impersonation.StartImpersonation;
using FSH.Modules.Identity.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FSH.Modules.Identity.Management;

/// <summary>
/// PLATFORM plane of the Identity bounded context: the cross-tenant impersonation surface — Start /
/// End / grant list / revoke, plus the <see cref="IImpersonationGrantService"/> behind them — in its
/// own assembly so a private/on-prem host can omit the whole thing at build time (no conditional compilation, no
/// runtime flag; the binary simply does not contain it).
///
/// What stays in core <c>IdentityModule</c> (order 100): the <c>ImpersonationGrant</c> entity, its EF
/// configuration and its <c>DbSet</c>. The table exists in both editions' schema — same reasoning as
/// the tenant provisioning tables — and moving an entity owned by <c>IdentityDbContext</c> would
/// reshape the EF model and force a migration nobody needs.
///
/// Order 101 keeps this module's registrations immediately after core Identity's, which is what keeps
/// the permission registration sequence (and therefore the order the permission catalog is served in)
/// byte-identical to the single-assembly arrangement. Both modules map into the same
/// <c>api/v{version:apiVersion}/identity</c> group — legal, since routing merges groups by template,
/// not by declaring module.
/// </summary>
public sealed class IdentityManagementModule : IModule
{
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Only the two grant-history permissions whose endpoints this assembly actually serves.
        // Registering them here is what keeps them out of a private build: no assembly, no permission.
        PermissionConstants.Register(IdentityPermissions.Management);

        builder.Services.AddScoped<IImpersonationGrantService, ImpersonationGrantService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var apiVersionSet = endpoints.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1))
            .ReportApiVersions()
            .Build();

        // Same group prefix core Identity uses — the two planes contribute different routes to it.
        var group = endpoints
            .MapGroup("api/v{version:apiVersion}/identity")
            .WithTags("Identity")
            .WithApiVersionSet(apiVersionSet);

        group.MapStartImpersonationEndpoint();
        group.MapEndImpersonationEndpoint();
        group.MapGetImpersonationGrantsEndpoint();
        group.MapRevokeImpersonationGrantEndpoint();
    }
}
