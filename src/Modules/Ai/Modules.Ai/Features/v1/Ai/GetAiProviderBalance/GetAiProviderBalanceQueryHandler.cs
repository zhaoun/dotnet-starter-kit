using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Services;
using Mediator;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiProviderBalance;

public sealed class GetAiProviderBalanceQueryHandler(IAiProviderBalanceService balanceService)
    : IQueryHandler<GetAiProviderBalanceQuery, AiProviderBalanceDto>
{
    public async ValueTask<AiProviderBalanceDto> Handle(GetAiProviderBalanceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return await balanceService.GetBalanceAsync(query.ProviderId, cancellationToken).ConfigureAwait(false);
    }
}