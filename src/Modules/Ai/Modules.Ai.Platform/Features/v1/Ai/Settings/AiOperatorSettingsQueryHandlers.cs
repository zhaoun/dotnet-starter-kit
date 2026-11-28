using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Settings;
using Mediator;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;

public sealed class GetAiOperatorSettingsQueryHandler(AiOperatorSettingsService settings)
    : IQueryHandler<GetAiOperatorSettingsQuery, AiOperatorSettingsDto>
{
    public ValueTask<AiOperatorSettingsDto> Handle(
        GetAiOperatorSettingsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return settings.GetAsync(cancellationToken);
    }
}

public sealed class UpdateAiOperatorSettingsCommandHandler(AiOperatorSettingsService settings)
    : ICommandHandler<UpdateAiOperatorSettingsCommand, AiOperatorSettingsDto>
{
    public ValueTask<AiOperatorSettingsDto> Handle(
        UpdateAiOperatorSettingsCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return settings.SetAsync(command.MaxIterations, cancellationToken);
    }
}
