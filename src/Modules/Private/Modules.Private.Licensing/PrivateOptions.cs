using System.ComponentModel.DataAnnotations;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// Private/on-prem edition settings, bound from the <c>PrivateOptions</c> config section (section name
/// equals type name — the repo convention) and validated at startup, so a misconfigured installation
/// fails on boot instead of silently running unlicensed.
///
/// The licensing module owns this type today because it is the only consumer of
/// <see cref="DataDirectory"/>; <see cref="OwnerEmail"/> and <see cref="TenantIdentifier"/> are read by
/// the private DbMigrator/seed path that the same composition root drives. Keeping them in one section
/// means a private deployment has exactly one block of edition-specific configuration to fill in.
/// </summary>
public sealed class PrivateOptions : IValidatableObject
{
    /// <summary>Substring every sample value in this repo carries; shipping one unchanged is a misconfiguration.</summary>
    private const string PlaceholderMarker = "replace-with";

    /// <summary>
    /// Directory holding <c>deployment-id.txt</c> and <c>license.json</c>. Created on demand if missing.
    /// Must be writable by the process and — for a multi-instance deployment — shared between instances
    /// (the license file is the single source of truth, not a per-node cache).
    /// </summary>
    [Required]
    public string DataDirectory { get; set; } = default!;

    /// <summary>
    /// Contact address of the organisation that owns this installation. Used by the private migrator when
    /// it seeds the single tenant; the licensing gate never reads it and nothing is ever sent to it.
    /// </summary>
    public string? OwnerEmail { get; set; }

    /// <summary>
    /// The single fixed tenant identifier the private edition installs. Required and non-empty: an empty
    /// tenant key would silently disable tenant-scoped queries rather than fail.
    /// </summary>
    [Required]
    public string TenantIdentifier { get; set; } = default!;

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // validationContext is unused (same as JwtOptions): S1172 exempts interface implementations, and
        // S4456 forbids mixing an argument guard into this iterator body.
        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            yield return new ValidationResult(
                "PrivateOptions:DataDirectory must be a non-empty path.", [nameof(DataDirectory)]);
        }

        if (string.IsNullOrWhiteSpace(TenantIdentifier))
        {
            yield return new ValidationResult(
                "PrivateOptions:TenantIdentifier must name the single tenant this installation serves.", [nameof(TenantIdentifier)]);
        }

        // Same spirit as JwtOptions rejecting "replace-with": a sample value that survives into a real
        // deployment is worse than no value, because everything looks configured and nothing is.
        if (ContainsPlaceholder(DataDirectory) || ContainsPlaceholder(TenantIdentifier) || ContainsPlaceholder(OwnerEmail))
        {
            yield return new ValidationResult(
                $"PrivateOptions still contains a sample placeholder ('{PlaceholderMarker}-…'). Set the real data directory, tenant identifier and owner e-mail before starting the private host.",
                [nameof(DataDirectory), nameof(TenantIdentifier), nameof(OwnerEmail)]);
        }
    }

    private static bool ContainsPlaceholder(string? value) =>
        value is not null && value.Contains(PlaceholderMarker, StringComparison.OrdinalIgnoreCase);
}
