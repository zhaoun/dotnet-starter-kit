using FSH.Modules.Ai.Contracts.v1.Ai.Sandbox;
using FluentValidation;

namespace FSH.Modules.Ai.Features.v1.Ai.Sandbox;

/// <summary>
/// Nothing to validate: the command carries no input and the target is the deployment's own sandbox
/// configuration. The class exists because a command handler without a validator is a silent gap.
/// </summary>
public sealed class CreateAiSandboxProbeCommandValidator : AbstractValidator<CreateAiSandboxProbeCommand>
{
    public CreateAiSandboxProbeCommandValidator()
    {
    }
}