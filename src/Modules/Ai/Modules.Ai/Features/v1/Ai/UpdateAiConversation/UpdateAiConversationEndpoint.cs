using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;

public static class UpdateAiConversationEndpoint
{
    /// <summary>All fields optional: rename, archive, restore or change approval mode.</summary>
    public sealed record UpdateAiConversationRequest(
        string? Title,
        AiConversationStatus? Status,
        AiApprovalMode? ApprovalMode);

    public sealed record SetAiConversationApprovalModeRequest(AiApprovalMode ApprovalMode);

    internal static RouteHandlerBuilder MapSetAiConversationApprovalModeEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPut("/conversations/{conversationId:guid}/approval-mode", async (
            Guid conversationId,
            SetAiConversationApprovalModeRequest body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var conversation = await mediator.Send(
                new UpdateAiConversationCommand(conversationId, ApprovalMode: body.ApprovalMode), ct);
            return TypedResults.Ok(conversation);
        })
        .WithName("SetAiConversationApprovalMode")
        .WithSummary("Set tool approval mode for an AI conversation")
        .RequirePermission(AiPermissions.Ai.Send, AiPermissions.Ai.Approve)
        .Produces<AiConversationDto>(StatusCodes.Status200OK);
    }

    internal static RouteHandlerBuilder MapUpdateAiConversationEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPatch("/conversations/{conversationId:guid}", async (
            Guid conversationId,
            UpdateAiConversationRequest body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var conversation = await mediator.Send(
                new UpdateAiConversationCommand(conversationId, body.Title, body.Status, body.ApprovalMode), ct);
            return TypedResults.Ok(conversation);
        })
        .WithName("UpdateAiConversation")
        .WithSummary("Rename, archive, restore or change tool approval mode for an AI conversation")
        .RequirePermission(AiPermissions.Ai.Update)
        .Produces<AiConversationDto>(StatusCodes.Status200OK);
    }
}
