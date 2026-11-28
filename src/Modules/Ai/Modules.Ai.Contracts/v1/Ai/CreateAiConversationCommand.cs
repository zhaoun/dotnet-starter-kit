using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Starts a new AI conversation owned by the calling user in the current tenant.
/// <paramref name="Title"/> is optional; an empty or whitespace title falls back to a default.
/// <paramref name="ModelId"/> optionally pins a catalog model id to the conversation; when omitted the
/// model is resolved from the tenant/platform default at send time. A supplied id must exist and be
/// configured, otherwise the request is rejected with a localized 400.
/// </summary>
public sealed record CreateAiConversationCommand(
    string? Title = null,
    string? ModelId = null,
    AiApprovalMode ApprovalMode = AiApprovalMode.AskEveryTime) : ICommand<Guid>;
