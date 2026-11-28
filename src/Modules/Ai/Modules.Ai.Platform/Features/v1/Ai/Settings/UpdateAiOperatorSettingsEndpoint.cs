using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Settings;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;

public static class UpdateAiOperatorSettingsEndpoint
{
    internal static RouteHandlerBuilder MapUpdateAiOperatorSettingsEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPut("/settings", async (
                UpdateAiOperatorSettingsCommand command,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(command, ct)))
            .WithName("UpdateAiOperatorSettings")
            .WithSummary("Update operator-editable AI runtime settings")
            .RequirePermission(AiPermissions.Ai.ManageSettings)
            .Produces<AiOperatorSettingsDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
}
