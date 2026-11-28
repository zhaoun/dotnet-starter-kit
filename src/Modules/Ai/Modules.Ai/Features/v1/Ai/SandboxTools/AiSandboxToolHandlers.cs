using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.Services;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxTools;
using Mediator;

namespace FSH.Modules.Ai.Features.v1.Ai.SandboxTools;

public sealed class ListAiSandboxToolsQueryHandler(IAiSandboxToolManager manager)
    : IQueryHandler<ListAiSandboxToolsQuery, PagedResponse<AiSandboxToolDto>>
{
    public ValueTask<PagedResponse<AiSandboxToolDto>> Handle(
        ListAiSandboxToolsQuery query,
        CancellationToken cancellationToken) => manager.ListAsync(query, cancellationToken);
}

public sealed class CreateAiSandboxToolCommandHandler(IAiSandboxToolManager manager)
    : ICommandHandler<CreateAiSandboxToolCommand, AiSandboxToolDto>
{
    public ValueTask<AiSandboxToolDto> Handle(
        CreateAiSandboxToolCommand command,
        CancellationToken cancellationToken) => manager.CreateAsync(command, cancellationToken);
}

public sealed class UpdateAiSandboxToolCommandHandler(IAiSandboxToolManager manager)
    : ICommandHandler<UpdateAiSandboxToolCommand, AiSandboxToolDto>
{
    public ValueTask<AiSandboxToolDto> Handle(
        UpdateAiSandboxToolCommand command,
        CancellationToken cancellationToken) => manager.UpdateAsync(command, cancellationToken);
}

public sealed class DeleteAiSandboxToolCommandHandler(IAiSandboxToolManager manager)
    : ICommandHandler<DeleteAiSandboxToolCommand, bool>
{
    public ValueTask<bool> Handle(DeleteAiSandboxToolCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return manager.DeleteAsync(command.ToolId, cancellationToken);
    }
}
