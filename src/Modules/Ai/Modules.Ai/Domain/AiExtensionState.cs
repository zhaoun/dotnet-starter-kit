using FSH.Framework.Core.Domain;

namespace FSH.Modules.Ai.Domain;

/// <summary>Deployment-wide operator override for a built-in AI extension.</summary>
public sealed class AiExtensionState : BaseEntity<Guid>, IGlobalEntity
{
    public string ExtensionId { get; private set; } = default!;
    public bool Enabled { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private AiExtensionState() { }

    public static AiExtensionState Create(string extensionId, bool enabled, DateTime updatedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extensionId);
        return new AiExtensionState
        {
            Id = Guid.CreateVersion7(),
            ExtensionId = extensionId.Trim(),
            Enabled = enabled,
            UpdatedAtUtc = updatedAtUtc,
        };
    }

    public void SetEnabled(bool enabled, DateTime updatedAtUtc) =>
        (Enabled, UpdatedAtUtc) = (enabled, updatedAtUtc);
}
