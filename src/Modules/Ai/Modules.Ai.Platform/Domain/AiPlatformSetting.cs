using FSH.Framework.Core.Domain;

namespace FSH.Modules.Ai.Platform.Domain;

public sealed class AiPlatformSetting : BaseEntity<Guid>, IGlobalEntity
{
    public string Key { get; private set; } = default!;

    public string Value { get; private set; } = default!;

    public DateTime UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    private AiPlatformSetting() { }

    public static AiPlatformSetting Create(string key, string value, DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return new AiPlatformSetting
        {
            Id = Guid.CreateVersion7(),
            Key = key,
            Value = value,
            UpdatedAtUtc = now,
            Version = 1,
        };
    }

    public void Update(string value, DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
        UpdatedAtUtc = now;
        Version++;
    }
}
