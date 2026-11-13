using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.Localization;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiUserModels;

public sealed class UpdateAiUserModelsCommandValidator : AbstractValidator<UpdateAiUserModelsCommand>
{
    public UpdateAiUserModelsCommandValidator(
        AiModelAccessService accessService,
        IStringLocalizer<AiResources> localizer)
    {
        ArgumentNullException.ThrowIfNull(accessService);
        ArgumentNullException.ThrowIfNull(localizer);

        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.AllowedModels).NotNull();

        // A tenant admin may only grant what the tenant itself has. A later tenant narrowing is
        // absorbed by the runtime intersection, not by rewriting user rows.
        RuleFor(x => x.AllowedModels)
            .MustAsync(async (models, ct) =>
            {
                IReadOnlySet<string> tenantEffective = await accessService
                    .GetTenantEffectiveModelsAsync(ct).ConfigureAwait(false);
                return models.All(tenantEffective.Contains);
            })
            .WithMessage(_ => localizer["Ai.UserModelsExceedTenant"]);

        RuleFor(x => x.AllowedModels)
            .Must(models => string.Join(',', models.Distinct(StringComparer.OrdinalIgnoreCase)).Length <= 4096)
            .WithMessage(_ => localizer["Ai.ModelsListTooLong"]);
    }
}