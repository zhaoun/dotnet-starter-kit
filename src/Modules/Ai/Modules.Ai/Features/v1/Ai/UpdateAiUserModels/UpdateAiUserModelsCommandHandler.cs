using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiUserModels;
using FSH.Modules.Ai.Services;
using FSH.Modules.Identity.Contracts.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiUserModels;

/// <summary>
/// Upserts the user's single access row within the current tenant. The unique (UserId, TenantId)
/// index backstops a concurrent first write.
/// </summary>
public sealed class UpdateAiUserModelsCommandHandler(
    AiDbContext dbContext,
    IOptions<AiOptions> options,
    AiModelAccessService accessService,
    IUserService userService)
    : ICommandHandler<UpdateAiUserModelsCommand, AiUserModelsDto>
{
    public async ValueTask<AiUserModelsDto> Handle(UpdateAiUserModelsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        _ = await userService.GetAsync(command.UserId.ToString(), cancellationToken).ConfigureAwait(false);

        AiUserModelAccess? row = await dbContext.AiUserModelAccess
            .FirstOrDefaultAsync(a => a.UserId == command.UserId, cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            row = AiUserModelAccess.Create(command.UserId, command.AllowedModels);
            dbContext.AiUserModelAccess.Add(row);
        }
        else
        {
            row.Update(command.AllowedModels);
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        IReadOnlySet<string> tenantEffective = await accessService
            .GetTenantEffectiveModelsAsync(cancellationToken).ConfigureAwait(false);

        return GetAiUserModelsQueryHandler.BuildDto(options.Value, tenantEffective, row);
    }
}