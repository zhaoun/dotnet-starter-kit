using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Private.Owner.Contracts.Authorization;
using FSH.Modules.Private.Owner.Contracts.Dtos;
using FSH.Modules.Private.Owner.Contracts.v1.GetBackupPlan;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Private.Owner.Features.v1.GetBackupPlan;

/// <summary><c>GET api/v1/system/backup-plan</c> — the operator's dump/restore procedure, pre-filled.</summary>
public static class GetBackupPlanEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/backup-plan", Handler)
            .WithName("GetBackupPlan")
            .WithSummary("Read the backup and restore procedure for this installation")
            .RequirePermission(OwnerPermissions.System.View)
            .WithDescription("Returns pg_dump / pg_restore command lines built from the live connection settings, the post-restore verification queries, and the ordered operator notes. The application never runs these commands.")
            .Produces<BackupPlanDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Ok<BackupPlanDto>> Handler(IMediator dispatcher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        var plan = await dispatcher.Send(new GetBackupPlanQuery(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(plan);
    }
}
