using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Soft-deletes a conversation. Its messages cascade with it; its token-usage rows survive, because
/// the ledger is billing-grade accounting and must outlive the transcript it was produced from.
/// </summary>
public sealed record DeleteAiConversationCommand(Guid ConversationId) : ICommand;
