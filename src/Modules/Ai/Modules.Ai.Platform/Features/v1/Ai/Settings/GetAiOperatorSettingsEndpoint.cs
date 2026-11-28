using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Settings;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;

public static class GetAiOperatorSettingsEndpoint
{
    internal static RouteHandlerBuilder MapGetAiOperatorSettingsEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/settings", async (IMediator mediator, CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(new GetAiOperatorSettingsQuery(), ct)))
            .WithName("GetAiOperatorSettings")
            .WithSummary("Get operator-editable AI runtime settings")
            .RequirePermission(AiPermissions.Ai.ManageSettings)
            .Produces<AiOperatorSettingsDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
}
