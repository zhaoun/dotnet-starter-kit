namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// Per-request agent identity, populated by the agent factory while the endpoint selects an agent and
/// read by the session store when it loads or saves. Scoped, so it travels with the request even
/// though the host resolves the store itself.
/// </summary>
internal sealed class AiAgentSessionContext
{
    public Guid ConversationId { get; set; }

    /// <summary>Vendor model string the ledger records, resolved by the agent factory.</summary>
    public string? ModelId { get; set; }

    public string? Fingerprint { get; set; }

    public string? EndpointHash { get; set; }
}