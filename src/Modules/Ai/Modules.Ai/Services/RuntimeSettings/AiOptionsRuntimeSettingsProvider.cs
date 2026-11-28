using FSH.Modules.Ai.Contracts.RuntimeSettings;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.RuntimeSettings;

public sealed class AiOptionsRuntimeSettingsProvider(IOptions<AiOptions> options) : IAiRuntimeSettingsProvider
{
    public ValueTask<int> GetMaxIterationsAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(options.Value.MaxIterations);
}
