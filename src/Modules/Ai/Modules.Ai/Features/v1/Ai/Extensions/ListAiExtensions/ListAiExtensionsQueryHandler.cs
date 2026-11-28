using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Extensions;
using Mediator;

namespace FSH.Modules.Ai.Features.v1.Ai.Extensions.ListAiExtensions;

public sealed class ListAiExtensionsQueryHandler(AiExtensionService extensions)
    : IQueryHandler<ListAiExtensionsQuery, IReadOnlyList<AiExtensionDto>>
{
    public ValueTask<IReadOnlyList<AiExtensionDto>> Handle(
        ListAiExtensionsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return extensions.ListAsync(cancellationToken);
    }
}
