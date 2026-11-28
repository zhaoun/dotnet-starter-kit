using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxTools;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.SandboxTools;

public static class CreateAiOperatorSandboxToolsEndpoint
{
    internal static RouteGroupBuilder MapSandboxTools(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/sandbox/tools")
            .WithTags("Ai")
            .RequirePermission(AiPermissions.Ai.ManageSandboxTools);

        group.MapGet("/", async (
                [AsParameters] ListAiSandboxToolsQuery query,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(query, ct)))
            .WithName("ListAiOperatorSandboxTools")
            .WithSummary("List Tencent AGSX sandbox tools")
            .Produces<PagedResponse<AiSandboxToolDto>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/", async (
                CreateAiSandboxToolCommand command,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Created($"/api/v1/ai/operator/sandbox/tools", await mediator.Send(command, ct)))
            .WithName("CreateAiOperatorSandboxTool")
            .WithSummary("Create a Tencent AGSX sandbox tool")
            .Produces<AiSandboxToolDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPut("/{toolId}", async (
                string toolId,
                UpdateAiSandboxToolCommand command,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(command with { ToolId = toolId }, ct)))
            .WithName("UpdateAiOperatorSandboxTool")
            .WithSummary("Update a Tencent AGSX sandbox tool")
            .Produces<AiSandboxToolDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapDelete("/{toolId}", async (
                string toolId,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(new DeleteAiSandboxToolCommand(toolId), ct)))
            .WithName("DeleteAiOperatorSandboxTool")
            .WithSummary("Delete a Tencent AGSX sandbox tool")
            .Produces<bool>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        return group;
    }
}
