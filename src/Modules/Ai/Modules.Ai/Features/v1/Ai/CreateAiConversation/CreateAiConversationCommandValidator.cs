using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;

public sealed class CreateAiConversationCommandValidator : AbstractValidator<CreateAiConversationCommand>
{
    public CreateAiConversationCommandValidator(
        IOptions<AiOptions> options,
        AiModelAccessService accessService,
        IStringLocalizer<AiResources> localizer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(accessService);
        ArgumentNullException.ThrowIfNull(localizer);

        AiOptions settings = options.Value;

        // Title is optional — an empty one falls back to AiConversation.DefaultTitle. Only bound it.
        RuleFor(x => x.Title).MaximumLength(200);
        RuleFor(x => x.ApprovalMode).IsInEnum();

        // ModelId is optional. When supplied it must name a catalog model whose provider is fully
        // configured (endpoint + key); an unknown or unconfigured id is a localized 400 here rather than
        // a 503 at send time. A null id leaves the conversation unpinned to resolve the default later.
        RuleFor(x => x.ModelId)
            .Must(modelId => string.IsNullOrWhiteSpace(modelId) || settings.IsConfigured(modelId))
            .WithMessage(_ => localizer["Ai.ModelNotFound"]);

        // The pin must also be granted to this user (tenant ∩ user access), not merely configured.
        RuleFor(x => x.ModelId)
            .MustAsync(async (modelId, ct) => await accessService
                .IsModelAllowedAsync(modelId, ct).ConfigureAwait(false))
            .WithMessage(_ => localizer["Ai.ModelForbidden"]);
    }
}
