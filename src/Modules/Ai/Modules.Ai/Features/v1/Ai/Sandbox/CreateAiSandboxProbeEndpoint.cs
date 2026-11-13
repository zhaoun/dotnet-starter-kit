using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.v1.Ai.Sandbox;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.Sandbox;

public static class CreateAiSandboxProbeEndpoint
{
    // Billable: it creates and releases one sandbox, so it is a POST and is gated like an action
    // rather than folded into the status read.
    internal static RouteHandlerBuilder MapCreateAiSandboxProbeEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/sandbox/probe", async (IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(new CreateAiSandboxProbeCommand(), ct)))
            .WithName("CreateAiSandboxProbe")
            .WithSummary("Test the sandbox against the live vendor and report capability gaps")
            .RequirePermission(AiPermissions.Ai.Monitor);
}