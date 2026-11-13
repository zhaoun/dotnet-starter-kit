namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// Canonical form of an agent session's partitions. Every partition is part of the session's
/// identity, so the stored form must be order-independent and compared exactly.
///
/// Plaintext rather than a hash on purpose: there are only one or two partitions, and a mismatch has
/// to be diagnosable. Over-long input is rejected, never truncated — a truncated key would silently
/// merge two callers' sessions.
/// </summary>
internal static class AiAgentSessionKeys
{
    public const int MaxLength = 512;

    private const string Separator = "\u001f";

    public static string Canonicalize(IReadOnlyDictionary<string, string>? partitions)
    {
        if (partitions is null || partitions.Count == 0)
        {
            return string.Empty;
        }

        string key = string.Join(
            Separator,
            partitions.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));

        return key.Length > MaxLength
            ? throw new ArgumentException($"Session partition key exceeds {MaxLength} characters.", nameof(partitions))
            : key;
    }

    public static bool Matches(string? stored, string current) =>
        string.Equals(stored ?? string.Empty, current, StringComparison.Ordinal);
}