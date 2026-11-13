using System.Net;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// The gates a run must pass before the agent is built. All of them run before the response stream
/// starts, so a refusal is an ordinary RFC 9457 problem document rather than an error frame inside a
/// 200 stream the client has already begun rendering.
/// </summary>
internal sealed class AiAgentRunPreflight(
    AiDbContext dbContext,
    ICurrentUser currentUser,
    IOptions<AiOptions> options,
    IUserService userService,
    AiAgentSessionContext sessionContext)
{
    public async Task<AiConversation> RunAsync(
        Guid conversationId,
        bool isApprovalResume,
        CancellationToken cancellationToken = default)
    {
        Guid userId = currentUser.GetUserId();
        if (userId == Guid.Empty)
        {
            throw new CustomException(
                "Cannot run the AI agent without an authenticated user.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Unauthorized)
                .Localized<AiResources>("Ai.CreatorRequired");
        }

        AiConversation conversation = await dbContext.AiConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.CreatedByUserId == userId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException($"AI conversation {conversationId} not found.")
                .Localized<AiResources>("Ai.ConversationNotFound", conversationId);

        if (conversation.Status == AiConversationStatus.Archived)
        {
            throw new CustomException(
                "This conversation is archived. Restore it before sending a message.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Conflict)
                .Localized<AiResources>("Ai.ConversationArchived");
        }

        AiOptions settings = options.Value;
        if (settings.PerUserTokenBudget24h > 0)
        {
            // Rolling 24h rather than a calendar day: no timezone question, and it is the window an
            // operator means by "a day of spend". Tenant-scoped by the default query filter.
            DateTime since = DateTime.UtcNow.AddDays(-1);
            long used = await dbContext.AiTokenUsages
                .Where(u => u.UserId == userId && u.OccurredAtUtc >= since)
                .SumAsync(u => (long)u.InputTokens + u.OutputTokens, cancellationToken)
                .ConfigureAwait(false);

            if (used >= settings.PerUserTokenBudget24h)
            {
                throw new CustomException(
                    $"The per-user AI token budget of {settings.PerUserTokenBudget24h} tokens for the last 24 hours is exhausted.",
                    (IEnumerable<string>?)null,
                    HttpStatusCode.TooManyRequests)
                    .Localized<AiResources>("Ai.UsageBudgetExceeded", settings.PerUserTokenBudget24h);
            }
        }

        // Resolving an approval is a separate permission from sending a message, and AG-UI carries both
        // through the same endpoint, so the distinction is made here rather than by a route.
        if (isApprovalResume
            && !await userService.HasPermissionAsync(
                userId.ToString(), AiPermissions.Ai.Approve, cancellationToken).ConfigureAwait(false))
        {
            throw new CustomException(
                "You do not have permission to resolve AI tool approvals.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Forbidden)
                .Localized<AiResources>("Ai.ApproveForbidden");
        }

        sessionContext.ConversationId = conversation.Id;
        return conversation;
    }
}