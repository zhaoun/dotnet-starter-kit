using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Private.Licensing.Contracts.Authorization;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using FSH.Modules.Private.Licensing.Contracts.v1.ImportLicense;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using System.Text;

namespace FSH.Modules.Private.Licensing.Features.v1.ImportLicense;

/// <summary>
/// <c>POST api/v1/licensing/import</c> — the request body IS the signed license document (send the file
/// as-is, e.g. <c>--data-binary @license.json</c>); it is not wrapped in another JSON object, so what
/// the vendor delivered is byte-for-byte what gets verified.
///
/// <para>
/// Named <c>Upsert…</c> rather than <c>Import…</c> because <c>Architecture.Tests</c>
/// (<c>EndpointConventionTests.Endpoint_Names_Should_Follow_Convention</c>) recognises a fixed verb
/// vocabulary that has no <em>Import</em>; the operation is exactly an upsert of the one license slot
/// this installation has, and the command it dispatches keeps the domain name <c>ImportLicenseCommand</c>.
/// </para>
/// </summary>
public static class UpsertLicenseEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPost("/import", Handler)
            .WithName("ImportLicense")
            .WithSummary("Install a vendor-signed license document")
            .RequirePermission(LicensingPermissions.License.Import)
            .WithDescription("Verifies the document offline (signature over the canonical payload bytes, under the public key named by keyId, bound to this deployment id) and replaces the stored license only when it passes. A rejected document answers 400 with the reason and leaves the installed license untouched.")
            .Produces<LicenseStatusDto>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Ok<LicenseStatusDto>> Handler(
        HttpContext context,
        IMediator dispatcher,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(dispatcher);

        string document;
        using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8))
        {
            document = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        var status = await dispatcher.Send(new ImportLicenseCommand(document), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(status);
    }
}
