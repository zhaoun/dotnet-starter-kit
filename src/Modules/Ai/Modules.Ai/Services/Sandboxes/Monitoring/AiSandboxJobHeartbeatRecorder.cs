using Microsoft.Extensions.Logging;

namespace FSH.Modules.Ai.Services.Sandboxes.Monitoring;

public interface IAiSandboxJobHeartbeatRecorder
{
    ValueTask StartedAsync(string jobName, CancellationToken cancellationToken = default);

    ValueTask SucceededAsync(string jobName, CancellationToken cancellationToken = default);

    ValueTask FailedAsync(string jobName, Exception exception, CancellationToken cancellationToken = default);
}

public sealed class AiSandboxJobHeartbeatRecorder(
    IAiSandboxDeploymentIdentity deployment,
    IAiSandboxMonitoringStore store,
    TimeProvider timeProvider,
    ILogger<AiSandboxJobHeartbeatRecorder> logger) : IAiSandboxJobHeartbeatRecorder
{
    public async ValueTask StartedAsync(string jobName, CancellationToken cancellationToken = default)
    {
        try
        {
            AiSandboxJobHeartbeat heartbeat = await LoadAsync(jobName, cancellationToken).ConfigureAwait(false);
            await SaveAsync(heartbeat with { LastStartedAtUtc = timeProvider.GetUtcNow().UtcDateTime }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not record sandbox job start for {Job}", jobName);
        }
    }

    public async ValueTask SucceededAsync(string jobName, CancellationToken cancellationToken = default)
    {
        try
        {
            AiSandboxJobHeartbeat heartbeat = await LoadAsync(jobName, cancellationToken).ConfigureAwait(false);
            await SaveAsync(heartbeat with
            {
                LastSucceededAtUtc = timeProvider.GetUtcNow().UtcDateTime,
                LastError = null,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not record sandbox job success for {Job}", jobName);
        }
    }

    public async ValueTask FailedAsync(string jobName, Exception exception, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);
        ArgumentNullException.ThrowIfNull(exception);

        try
        {
            AiSandboxJobHeartbeat heartbeat = await LoadAsync(jobName, cancellationToken).ConfigureAwait(false);
            await SaveAsync(heartbeat with
            {
                LastFailedAtUtc = timeProvider.GetUtcNow().UtcDateTime,
                LastError = exception.GetType().Name,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception recordingException) when (recordingException is not OperationCanceledException)
        {
            logger.LogWarning(recordingException, "Could not record sandbox job failure for {Job}", jobName);
        }
    }

    private async ValueTask<AiSandboxJobHeartbeat> LoadAsync(string jobName, CancellationToken cancellationToken)
    {
        AiSandboxJobHeartbeat? heartbeat = await store
            .GetHeartbeatAsync(deployment.Id, jobName, cancellationToken)
            .ConfigureAwait(false);
        return heartbeat ?? new AiSandboxJobHeartbeat(jobName, null, null, null, null);
    }

    private ValueTask SaveAsync(AiSandboxJobHeartbeat heartbeat, CancellationToken cancellationToken) =>
        store.SetHeartbeatAsync(deployment.Id, heartbeat, cancellationToken);
}
