using FluentValidation;
using FSH.Modules.Ai.Contracts.RuntimeSettings;
using FSH.Modules.Ai.Contracts.v1.Ai.Settings;
using FSH.Modules.Ai.Platform.Localization;
using Microsoft.Extensions.Localization;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;

public sealed class UpdateAiOperatorSettingsCommandValidator : AbstractValidator<UpdateAiOperatorSettingsCommand>
{
    private readonly IStringLocalizer<AiPlatformResources> _localizer;

    public UpdateAiOperatorSettingsCommandValidator(IStringLocalizer<AiPlatformResources> localizer)
    {
        _localizer = localizer;

        RuleFor(x => x.MaxIterations)
            .Must(value => value is null
                || value >= AiRuntimeSettingsLimits.MinimumIterations
                && value <= AiRuntimeSettingsLimits.MaximumIterations)
            .WithMessage(_ => _localizer[
                "Validation.AiMaxIterationsRange",
                AiRuntimeSettingsLimits.MinimumIterations,
                AiRuntimeSettingsLimits.MaximumIterations]);
    }
}
