using FSH.Modules.Ai.Services.Sandboxes.Monitoring;
using Hangfire;

namespace FSH.Modules.Ai.Jobs;

[AutomaticRetry(Attempts = 3, DelaysInSeconds = [30, 120, 600])]
public sealed class SandboxMonitoringJob(AiSandboxMonitoringCollector collector)
{
    public Task RunAsync(CancellationToken cancellationToken) =>
        collector.CaptureAsync(cancellationToken).AsTask();
}
