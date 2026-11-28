using FSH.Framework.Core.Domain;

namespace FSH.Modules.Ai.Domain;

/// <summary>
/// One tool invocation, kept for metering. This is the only evidence of what a sandbox actually cost,
/// so it records the trigger and the outcome rather than just a duration.
/// </summary>
public sealed class AiSandboxInvocation : BaseEntity<Guid>
{
    public Guid LeaseId { get; private set; }

    public Guid? ConversationId { get; private set; }

    /// <summary>Which tool ran: read_file / execute_script / write_file / save_artifact / run_skill_script.</summary>
    public string ToolName { get; private set; } = default!;

    /// <summary>Why it ran — the user asked, or a previous tool's output called for it.</summary>
    public string Reason { get; private set; } = default!;

    public DateTime StartedAtUtc { get; private set; }

    public long DurationMs { get; private set; }

    /// <summary>Bytes of any artifact the call produced; 0 for reads and for failures.</summary>
    public long ArtifactBytes { get; private set; }

    /// <summary>False when the command itself failed, which is a normal outcome and still costs money.</summary>
    public bool Succeeded { get; private set; }

    private AiSandboxInvocation() { }

    public static AiSandboxInvocation Record(
        Guid leaseId,
        Guid? conversationId,
        string toolName,
        string reason,
        DateTime startedAtUtc,
        long durationMs,
        long artifactBytes,
        bool succeeded)
    {
        if (leaseId == Guid.Empty)
        {
            throw new ArgumentException("An invocation needs a lease.", nameof(leaseId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (durationMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(durationMs), "A duration cannot be negative.");
        }

        return new AiSandboxInvocation
        {
            Id = Guid.CreateVersion7(),
            LeaseId = leaseId,
            ConversationId = conversationId,
            ToolName = toolName.Trim(),
            Reason = reason.Trim(),
            StartedAtUtc = startedAtUtc,
            DurationMs = durationMs,
            ArtifactBytes = artifactBytes < 0 ? 0 : artifactBytes,
            Succeeded = succeeded,
        };
    }
}