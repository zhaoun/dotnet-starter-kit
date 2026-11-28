namespace FSH.Modules.Ai.Contracts.RuntimeSettings;

public static class AiRuntimeSettingsLimits
{
    public const int DefaultIterations = 8;
    public const int MinimumIterations = 1;
    public const int MaximumIterations = 50;
}

public interface IAiRuntimeSettingsProvider
{
    ValueTask<int> GetMaxIterationsAsync(CancellationToken cancellationToken = default);
}
