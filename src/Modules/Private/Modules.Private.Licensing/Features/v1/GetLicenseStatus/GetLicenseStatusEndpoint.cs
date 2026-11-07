using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Private.Licensing.Contracts.Authorization;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using FSH.Modules.Private.Licensing.Contracts.v1.GetLicenseStatus;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Private.Licensing.Features.v1.GetLicenseStatus;

/// <summary><c>GET api/v1/licensing</c> — the license state of this installation.</summary>
public static class GetLicenseStatusEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/", Handler)
            .WithName("GetLicenseStatus")
            .WithSummary("Read the installed license and the enforcement state it produces")
            .RequirePermission(LicensingPermissions.License.View)
            .WithDescription("Verifies the stored license document against the public keys compiled into this build and reports state, edition, entitlement dates and the deployment id. Offline by construction — nothing here contacts the vendor.")
            .Produces<LicenseStatusDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Ok<LicenseStatusDto>> Handler(
        IMediator dispatcher,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        var status = await dispatcher.Send(new GetLicenseStatusQuery(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(status);
    }
}
