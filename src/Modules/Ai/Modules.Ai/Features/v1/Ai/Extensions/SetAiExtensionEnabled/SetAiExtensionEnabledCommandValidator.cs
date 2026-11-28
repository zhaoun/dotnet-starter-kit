using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai.Extensions;
using FSH.Modules.Ai.Localization;
using Microsoft.Extensions.Localization;

namespace FSH.Modules.Ai.Features.v1.Ai.Extensions.SetAiExtensionEnabled;

public sealed class SetAiExtensionEnabledCommandValidator : AbstractValidator<SetAiExtensionEnabledCommand>
{
    public SetAiExtensionEnabledCommandValidator(IStringLocalizer<AiResources> localizer)
    {
        RuleFor(x => x.ExtensionId)
            .NotEmpty()
            .MaximumLength(64)
            .WithMessage(_ => localizer["Validation.AiExtensionIdRequired"]);
    }
}
