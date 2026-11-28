using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxTools;

namespace FSH.Modules.Ai.Contracts.Services;

public interface IAiSandboxToolManager
{
    ValueTask<PagedResponse<AiSandboxToolDto>> ListAsync(
        ListAiSandboxToolsQuery query,
        CancellationToken cancellationToken = default);

    ValueTask<AiSandboxToolDto> CreateAsync(
        CreateAiSandboxToolCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<AiSandboxToolDto> UpdateAsync(
        UpdateAiSandboxToolCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<bool> DeleteAsync(string toolId, CancellationToken cancellationToken = default);
}
