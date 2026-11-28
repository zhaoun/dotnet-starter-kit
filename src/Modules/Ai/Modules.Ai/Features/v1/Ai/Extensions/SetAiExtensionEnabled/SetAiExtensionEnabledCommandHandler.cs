using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.Extensions;
using Mediator;

namespace FSH.Modules.Ai.Features.v1.Ai.Extensions.SetAiExtensionEnabled;

public sealed class SetAiExtensionEnabledCommandHandler(AiExtensionService extensions)
    : ICommandHandler<SetAiExtensionEnabledCommand, AiExtensionDto>
{
    public ValueTask<AiExtensionDto> Handle(
        SetAiExtensionEnabledCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return extensions.SetEnabledAsync(command.ExtensionId, command.Enabled, cancellationToken);
    }
}
