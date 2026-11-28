using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Extensions;
using FSH.Modules.Private.Owner.Contracts.Authorization;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Private.Owner.Features.v1.AiExtensions;

public static class GetAiExtensionsEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/extensions", async (IMediator mediator, CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(new ListAiExtensionsQuery(), ct)))
            .WithName("ListLocalAiExtensions")
            .WithSummary("List this installation's AI extension packs")
            .RequirePermission(OwnerPermissions.System.AiExtensionsManage)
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
            .WithName("SetLocalAiExtensionEnabled")
            .WithSummary("Enable or disable a local AI extension pack")
            .RequirePermission(OwnerPermissions.System.AiExtensionsManage)
            .Produces<AiExtensionDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
}
