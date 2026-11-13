using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Sandbox;
using FSH.Modules.Ai.Services.Sandboxes;
using Mediator;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.Sandbox;

/// <summary>
/// Projects the deployment's sandbox configuration and the capability picture it resolves to. Pure
/// read: it never contacts the vendor, so the page can render without a live connection.
/// </summary>
public sealed class GetAiSandboxStatusQueryHandler(IOptions<AiOptions> options)
    : IQueryHandler<GetAiSandboxStatusQuery, AiSandboxStatusDto>
{
    public ValueTask<AiSandboxStatusDto> Handle(GetAiSandboxStatusQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        AiSandboxOptions sandbox = options.Value.Sandbox;
        AiSandboxCapabilities capabilities = sandbox.ResolveCapabilities();

        List<AiSandboxCapabilityDto> items =
        [
            new(nameof(capabilities.Pause), capabilities.Pause.ToString()),
            new(nameof(capabilities.Snapshot), capabilities.Snapshot.ToString()),
            new(nameof(capabilities.StorageMounts), capabilities.StorageMounts.ToString()),
            new(nameof(capabilities.Persistent), capabilities.Persistent.ToString()),
        ];

        return ValueTask.FromResult(new AiSandboxStatusDto(
            sandbox.IsConfigured,
            sandbox.Backend,
            sandbox.Domain,
            sandbox.ControlPlaneBase,
            sandbox.Template,
            new AiSandboxCapabilitiesDto(items, capabilities.MaxConcurrentInstances, capabilities.MaxTimeoutSeconds)));
    }
}

/// <summary>
/// Runs the connection test. Billable — it creates and immediately releases one sandbox — so the
/// endpoint that exposes it is gated separately from the read above.
/// </summary>
public sealed class CreateAiSandboxProbeCommandHandler(AiSandboxCapabilityProbe probe)
    : ICommandHandler<CreateAiSandboxProbeCommand, AiSandboxProbeResultDto>
{
    public async ValueTask<AiSandboxProbeResultDto> Handle(
        CreateAiSandboxProbeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        AiSandboxProbeResult result = await probe.RunAsync(cancellationToken).ConfigureAwait(false);

        return new AiSandboxProbeResultDto(
            result.Status.ToString(),
            result.Diagnostics,
            [.. result.Gaps.Select(g => new AiSandboxCapabilityGapDto(
                g.Capability, g.Declared.ToString(), g.Observed.ToString()))]);
    }
}