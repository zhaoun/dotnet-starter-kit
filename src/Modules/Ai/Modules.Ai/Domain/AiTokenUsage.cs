using FSH.Framework.Core.Domain;

namespace FSH.Modules.Ai.Domain;

/// <summary>
/// One provider call's token consumption. The Ai module's own ledger — deliberately <b>not</b> a
/// <c>QuotaResource</c>, because that enum is protected framework surface and a tenant's AI spend is
/// this module's accounting, not a platform-wide quota knob.
///
/// Tenant scoping comes from the Finbuckle shadow property that <c>BaseDbContext</c> applies by
/// default, so there is no <c>TenantId</c> property here on purpose.
///
/// Not soft-deletable: ledger rows must outlive the conversation they were produced from, or deleting
/// a transcript would silently erase spend.
/// </summary>
public sealed class AiTokenUsage : BaseEntity<Guid>
{
    public Guid UserId { get; private set; }

    /// <summary>Null for a call that does not belong to a conversation.</summary>
    public Guid? ConversationId { get; private set; }

    public string Model { get; private set; } = default!;

    public int InputTokens { get; private set; }

    public int OutputTokens { get; private set; }

    /// <summary>Tokens served from the provider's prompt cache, which most vendors bill at a lower rate.</summary>
    public int CachedReadTokens { get; private set; }

    public DateTime OccurredAtUtc { get; private set; }

    private AiTokenUsage() { }

    /// <summary>
    /// Records one provider call. <paramref name="occurredAtUtc"/> defaults to now; pass it explicitly
    /// when writing up a call that finished earlier, which is also what makes the ledger's time window
    /// testable without a clock.
    /// </summary>
    public static AiTokenUsage Record(
        Guid userId,
        Guid? conversationId,
        string model,
        int inputTokens,
        int outputTokens,
        int cachedReadTokens,
        DateTime? occurredAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        return new AiTokenUsage
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            ConversationId = conversationId,
            Model = model.Trim(),
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CachedReadTokens = cachedReadTokens,
            OccurredAtUtc = occurredAtUtc ?? DateTime.UtcNow,
        };
    }
}
