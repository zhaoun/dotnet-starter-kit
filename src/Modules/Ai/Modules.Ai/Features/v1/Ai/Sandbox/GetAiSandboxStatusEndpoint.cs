using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.v1.Ai.Sandbox;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.Sandbox;

public static class GetAiSandboxStatusEndpoint
{
    internal static RouteHandlerBuilder MapGetAiSandboxStatusEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/sandbox", async (IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(new GetAiSandboxStatusQuery(), ct)))
            .WithName("GetAiSandboxStatus")
            .WithSummary("Read the configured sandbox and its capability picture")
            .RequirePermission(AiPermissions.Ai.Monitor);
}