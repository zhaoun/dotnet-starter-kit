using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Extensions;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.Extensions;

public static class GetAiOperatorExtensionsEndpoint
{
    internal static RouteHandlerBuilder MapGet(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/extensions", async (IMediator mediator, CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(new ListAiExtensionsQuery(), ct)))
            .WithName("ListAiOperatorExtensions")
            .WithSummary("List built-in AI extension packs")
            .RequirePermission(AiPermissions.Ai.ManageExtensions)
            .Produces<IReadOnlyList<AiExtensionDto>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

    internal static RouteHandlerBuilder MapSetEnabled(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPut("/extensions/{extensionId}/enabled", async (
                string extensionId,
                SetAiExtensionEnabledRequest request,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(
                    new SetAiExtensionEnabledCommand(extensionId, request.Enabled), ct)))
            .WithName("SetAiOperatorExtensionEnabled")
            .WithSummary("Enable or disable a built-in AI extension pack")
            .RequirePermission(AiPermissions.Ai.ManageExtensions)
            .Produces<AiExtensionDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
}
