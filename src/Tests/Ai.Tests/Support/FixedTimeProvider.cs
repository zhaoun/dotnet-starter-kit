namespace Ai.Tests.Support;

/// <summary>
/// Pins "now" so a time-window query is testable without sleeping or flaking near a boundary.
/// </summary>
internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}
