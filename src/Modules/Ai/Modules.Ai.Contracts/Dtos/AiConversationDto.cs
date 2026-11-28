namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// What the reader should expect from file operations right now. This is a promise about latency and
/// availability, not about the vendor — the client never learns which backend is behind it.
/// </summary>
public enum AiSandboxRuntimeStatus
{
    /// <summary>No sandbox is configured; the assistant has no file tools at all.</summary>
    Off = 0,

    /// <summary>A sandbox is attached to this conversation and file work starts immediately.</summary>
    Ready = 1,

    /// <summary>None attached: it is built on demand, so the first file operation costs a few seconds.</summary>
    Cold = 2,

    /// <summary>
    /// Attached but parked: compute is stopped and the workspace is kept. The next file operation
    /// wakes it, which costs a few seconds.
    /// </summary>
    Suspended = 3,
}

/// <summary>
/// Read-side projection of an AI conversation.
///
/// Deliberately omits the agent-resumption state (<c>SessionState</c>, <c>SessionContinuationId</c>,
/// <c>AgentFingerprint</c>, <c>ProviderEndpointHash</c>): a provider-side continuation id is not an
/// authorization boundary, so it never leaves the server. Clients address a conversation by
/// <see cref="Id"/> only, and every resume re-checks the authenticated user and tenant.
///
/// Messages are returned by a dedicated endpoint to keep this DTO small.
///
/// <see cref="ModelId"/> is the catalog model id pinned at creation (null when the conversation rides
/// the tenant/platform default). It is a product-level id, never the vendor model string or a secret.
/// </summary>
public sealed record AiConversationDto(
    Guid Id,
    string Title,
    AiConversationStatus Status,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    int MessageCount,
    string? ModelId,
    AiApprovalMode ApprovalMode,
    bool FileToolsEnabled,
    AiSandboxRuntimeStatus SandboxStatus);
