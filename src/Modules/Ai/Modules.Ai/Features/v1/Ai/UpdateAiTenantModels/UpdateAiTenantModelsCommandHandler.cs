using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Features.v1.Ai.GetAiTenantModels;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiTenantModels;

/// <summary>
/// Upserts the tenant's single access row. The unique index on the shadow TenantId is the backstop
/// for a concurrent first write; the loser surfaces as a DbUpdateException, which is acceptable.
/// </summary>
public sealed class UpdateAiTenantModelsCommandHandler(AiDbContext dbContext, IOptions<AiOptions> options)
    : ICommandHandler<UpdateAiTenantModelsCommand, AiTenantModelsDto>
{
    public async ValueTask<AiTenantModelsDto> Handle(UpdateAiTenantModelsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        AiTenantModelSettings? row = await dbContext.AiTenantModelSettings
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            row = AiTenantModelSettings.Create(command.AllowedModels, command.DefaultModel);
            dbContext.AiTenantModelSettings.Add(row);
        }
        else
        {
            row.Update(command.AllowedModels, command.DefaultModel);
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return GetAiTenantModelsQueryHandler.BuildDto(options.Value, row);
    }
}