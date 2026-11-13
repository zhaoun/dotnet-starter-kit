using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Services;
using Mediator;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiModels;

/// <summary>
/// The model catalog as the current user may use it: platform catalog ∩ tenant access ∩ user access,
/// keeping only fully configured providers, ordered by display name, marking the effective default.
/// An unconfigured deployment — or a user with no granted models — returns an empty list (200), not a 503.
/// </summary>
public sealed class GetAiModelsQueryHandler(IOptions<AiOptions> options, AiModelAccessService accessService)
    : IQueryHandler<GetAiModelsQuery, IReadOnlyList<AiModelDto>>
{
    public async ValueTask<IReadOnlyList<AiModelDto>> Handle(GetAiModelsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        AiOptions settings = options.Value;
        AiModelAccess access = await accessService
            .ResolveForCurrentUserAsync(cancellationToken).ConfigureAwait(false);

        IReadOnlyList<AiModelDto> models = settings.Models
            .Where(entry => access.AllowedModelIds.Contains(entry.Key) && settings.IsConfigured(entry.Key))
            .OrderBy(entry => entry.Value.DisplayName ?? entry.Key, StringComparer.Ordinal)
            .Select(entry => new AiModelDto(
                entry.Key,
                string.IsNullOrWhiteSpace(entry.Value.DisplayName) ? entry.Key : entry.Value.DisplayName,
                entry.Value.Capabilities,
                access.DefaultModelId is not null
                    && string.Equals(entry.Key, access.DefaultModelId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return models;
    }
}