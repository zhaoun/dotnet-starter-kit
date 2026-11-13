using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Localization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiTenantModels;

public sealed class UpdateAiTenantModelsCommandValidator : AbstractValidator<UpdateAiTenantModelsCommand>
{
    public UpdateAiTenantModelsCommandValidator(
        IOptions<AiOptions> options,
        IStringLocalizer<AiResources> localizer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(localizer);

        AiOptions settings = options.Value;

        RuleFor(x => x.AllowedModels).NotNull();

        // Every id must exist in the platform catalog. Unconfigured entries are allowed — the operator
        // can grant a model before its provider key lands; it simply cannot serve a turn yet.
        RuleFor(x => x.AllowedModels)
            .Must(models => models.All(settings.Models.ContainsKey))
            .WithMessage(_ => localizer["Ai.ModelNotInCatalog"]);

        RuleFor(x => x.DefaultModel)
            .Must((command, defaultModel) => string.IsNullOrWhiteSpace(defaultModel)
                || command.AllowedModels.Contains(defaultModel, StringComparer.OrdinalIgnoreCase))
            .WithMessage(_ => localizer["Ai.DefaultModelNotInList"]);

        // The list persists as one CSV column; bound it here so a huge list is a 400, not a truncation.
        RuleFor(x => x.AllowedModels)
            .Must(models => string.Join(',', models.Distinct(StringComparer.OrdinalIgnoreCase)).Length <= 4096)
            .WithMessage(_ => localizer["Ai.ModelsListTooLong"]);
    }
}