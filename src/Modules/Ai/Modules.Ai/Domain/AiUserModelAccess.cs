using FSH.Framework.Core.Domain;

namespace FSH.Modules.Ai.Domain;

/// <summary>
/// One user's model access within a tenant: the allowed subset of the tenant's effective model set.
/// A missing row means "inherit the tenant's set"; a row with an empty list disables AI for the user.
/// Tenant scoping comes from the Finbuckle shadow property BaseDbContext applies by default.
/// </summary>
public sealed class AiUserModelAccess : BaseEntity<Guid>
{
    public Guid UserId { get; private set; }

    public string AllowedModelsCsv { get; private set; } = default!;

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? UpdatedAtUtc { get; private set; }

    private AiUserModelAccess() { }

    public static AiUserModelAccess Create(Guid userId, string[] allowedModels)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A model access row requires a user.", nameof(userId));
        }

        ArgumentNullException.ThrowIfNull(allowedModels);

        return new AiUserModelAccess
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            AllowedModelsCsv = Normalize(allowedModels),
            CreatedAtUtc = DateTime.UtcNow,
        };
    }

    public void Update(string[] allowedModels)
    {
        ArgumentNullException.ThrowIfNull(allowedModels);

        AllowedModelsCsv = Normalize(allowedModels);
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