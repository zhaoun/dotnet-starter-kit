using FSH.Framework.Core.Domain;

namespace FSH.Modules.Ai.Domain;

/// <summary>
/// One tenant's model access: the allowed subset of the platform catalog and the tenant default.
/// A missing row means "inherit every configured platform model"; a row with an empty list disables
/// AI for the tenant. Tenant scoping comes from the Finbuckle shadow property BaseDbContext applies
/// by default, so there is no TenantId property here on purpose.
/// </summary>
public sealed class AiTenantModelSettings : BaseEntity<Guid>
{
    public string AllowedModelsCsv { get; private set; } = default!;

    public string? DefaultModel { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? UpdatedAtUtc { get; private set; }

    private AiTenantModelSettings() { }

    public static AiTenantModelSettings Create(string[] allowedModels, string? defaultModel)
    {
        ArgumentNullException.ThrowIfNull(allowedModels);

        return new AiTenantModelSettings
        {
            Id = Guid.CreateVersion7(),
            AllowedModelsCsv = Normalize(allowedModels),
            DefaultModel = string.IsNullOrWhiteSpace(defaultModel) ? null : defaultModel.Trim(),
            CreatedAtUtc = DateTime.UtcNow,
        };
    }

    public void Update(string[] allowedModels, string? defaultModel)
    {
        ArgumentNullException.ThrowIfNull(allowedModels);

        AllowedModelsCsv = Normalize(allowedModels);
        DefaultModel = string.IsNullOrWhiteSpace(defaultModel) ? null : defaultModel.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public string[] GetAllowedModels() =>
        AllowedModelsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Normalize(string[] models) =>
        string.Join(',', models
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => m, StringComparer.Ordinal));
}