using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai.Sandbox;

/// <summary>Read the configured sandbox and its effective capability picture.</summary>
public sealed record GetAiSandboxStatusQuery : IQuery<AiSandboxStatusDto>;

/// <summary>
/// Test the configured sandbox against the live vendor and report where it disagrees with what the
/// deployment declares. Creates and immediately releases one sandbox, so it is billable.
/// </summary>
public sealed record CreateAiSandboxProbeCommand : ICommand<AiSandboxProbeResultDto>;