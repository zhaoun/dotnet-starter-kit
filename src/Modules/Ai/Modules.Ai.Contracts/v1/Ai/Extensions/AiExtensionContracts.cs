using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai.Extensions;

public sealed record ListAiExtensionsQuery : IQuery<IReadOnlyList<AiExtensionDto>>;

public sealed record SetAiExtensionEnabledCommand(string ExtensionId, bool Enabled)
    : ICommand<AiExtensionDto>;

public sealed record SetAiExtensionEnabledRequest(bool Enabled);
