using FSH.Framework.Core.Domain;
using FSH.Modules.Ai.Contracts.Dtos;

namespace FSH.Modules.Ai.Domain;

/// <summary>
/// An AI conversation: the aggregate that owns its transcript.
///
/// <para>
/// The session fields persist the agent's serialized session so a run can be suspended on an approval
/// and resumed in another request. The provider is explicit that reusing a session against a changed
/// configuration produces an invalid context, so a resume has to compare <see cref="AgentFingerprint"/>
/// (model + instructions + toolset) and <see cref="ProviderEndpointHash"/> before deserializing.
/// <see cref="SessionPartitionKey"/> carries the session's partitions and is part of its identity.
/// </para>
///
/// <para>
/// <see cref="SessionContinuationId"/> is provider-side state and is never an authorization boundary:
/// it stays on the server, clients address a conversation by <see cref="BaseEntity{TId}.Id"/>, and any
/// resume re-checks the authenticated user and tenant.
/// </para>
/// </summary>
public sealed class AiConversation : AggregateRoot<Guid>, ISoftDeletable
{
    /// <summary>Title given to a conversation the caller did not name. Data, not a message: not localized.</summary>
    public const string DefaultTitle = "New conversation";

    private readonly List<AiMessage> _messages = [];

    public string Title { get; private set; } = default!;

    public AiConversationStatus Status { get; private set; }

    public AiApprovalMode ApprovalMode { get; private set; } = AiApprovalMode.AskEveryTime;

    public Guid CreatedByUserId { get; private set; }

    /// <summary>
    /// Catalog model id pinned when the conversation was created, or null when it rides the
    /// tenant/platform default resolved at send time. A product-level id — never the vendor model
    /// string. If the pinned id later disappears from configuration, a turn fails rather than silently
    /// falling back to a different model.
    /// </summary>
    public string? ModelId { get; private set; }

    /// <summary>Serialized agent session, or null until one has been suspended.</summary>
    public byte[]? SessionState { get; private set; }

    /// <summary>
    /// Canonical form of the agent session's partitions. Part of the session's logical identity
    /// alongside <see cref="BaseEntity{TId}.Id"/>: a lookup whose partitions differ is refused, never
    /// served from another caller's session.
    /// </summary>
    public string? SessionPartitionKey { get; private set; }

    /// <summary>Hash of the agent definition (model + instructions + toolset) the session belongs to.</summary>
    public string? AgentFingerprint { get; private set; }

    /// <summary>SHA-256 of the resolved provider endpoint. A hash, so the URL and key are never stored here.</summary>
    public string? ProviderEndpointHash { get; private set; }

    // Still unwritten: background responses are not part of this slice.
#pragma warning disable S1144 // EF Core writes this setter via reflection
    /// <summary>Provider-side continuation/thread id. Server-only; never returned to a client.</summary>
    public string? SessionContinuationId { get; private set; }
#pragma warning restore S1144

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? UpdatedAtUtc { get; private set; }

    // Setters are populated by AuditableEntitySaveChangesInterceptor via EF Core's
    // entry.Property(...).CurrentValue — invisible to static analysis.
#pragma warning disable S1144 // EF Core writes these setters via reflection
    public bool IsDeleted { get; private set; }
    public DateTimeOffset? DeletedOnUtc { get; private set; }
    public string? DeletedBy { get; private set; }
#pragma warning restore S1144

    /// <summary>The transcript. Read through a count subquery rather than materialized by list endpoints.</summary>
    public IReadOnlyCollection<AiMessage> Messages => _messages.AsReadOnly();

    private AiConversation() { }

    public static AiConversation Create(
        string? title, Guid createdByUserId, string? modelId = null, AiApprovalMode approvalMode = AiApprovalMode.AskEveryTime)
    {
        if (createdByUserId == Guid.Empty)
        {
            throw new ArgumentException("A conversation requires a creator.", nameof(createdByUserId));
        }

        return new AiConversation
        {
            Id = Guid.CreateVersion7(),
            Title = string.IsNullOrWhiteSpace(title) ? DefaultTitle : title.Trim(),
            Status = AiConversationStatus.Active,
            ApprovalMode = approvalMode,
            CreatedByUserId = createdByUserId,
            ModelId = string.IsNullOrWhiteSpace(modelId) ? null : modelId.Trim(),
            CreatedAtUtc = DateTime.UtcNow,
        };
    }

    /// <summary>
    /// Appends a transcript row through the aggregate, so the conversation stays the consistency
    /// boundary and messages are never persisted on their own.
    /// </summary>
    public Guid AddMessage(AiMessageRole role, string content, int inputTokens = 0, int outputTokens = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);

        var message = AiMessage.Create(Id, role, content.Trim(), inputTokens, outputTokens);
        _messages.Add(message);
        UpdatedAtUtc = DateTime.UtcNow;
        return message.Id;
    }

    /// <summary>
    /// Appends a tool or approval row through the aggregate. <paramref name="content"/> is the
    /// readable summary; <paramref name="payload"/> carries the JSON the resume path reads back.
    /// </summary>
    public Guid AddToolMessage(
        AiMessageRole role,
        string content,
        string toolName,
        string toolCallId,
        string? payload)
    {
        var message = AiMessage.CreateTool(Id, role, content, toolName, toolCallId, payload);
        _messages.Add(message);
        UpdatedAtUtc = DateTime.UtcNow;
        return message.Id;
    }

    /// <summary>
    /// Stores the serialized agent session and the identity it belongs to. The caller compares the
    /// fingerprint and endpoint hash before deserializing; the aggregate only guards shape.
    /// </summary>
    public void AttachSession(byte[] sessionState, string partitionKey, string fingerprint, string endpointHash)
    {
        ArgumentNullException.ThrowIfNull(sessionState);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointHash);

        SessionState = sessionState;
        SessionPartitionKey = partitionKey;
        AgentFingerprint = fingerprint;
        ProviderEndpointHash = endpointHash;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Drops the agent session without touching the transcript. Deleting the conversation itself is
    /// a separate operation — losing agent state must not lose history.
    /// </summary>
    public void ClearSession()
    {
        SessionState = null;
        SessionPartitionKey = null;
        AgentFingerprint = null;
        ProviderEndpointHash = null;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Renames the conversation.</summary>
    public void Rename(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        Title = title.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Re-pins the conversation to a catalog model. The caller checks the model against the catalog
    /// and the caller's access before pinning — the aggregate only guards shape.
    /// </summary>
    public void PinModel(string modelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        ModelId = modelId.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void SetApprovalMode(AiApprovalMode approvalMode)
    {
        ApprovalMode = approvalMode;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Archives or restores the conversation. An archived conversation refuses new messages.</summary>
    public void SetStatus(AiConversationStatus status)
    {
        Status = status;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
