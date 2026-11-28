using System.Text.Json;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services.Agent.Extensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSH.Modules.Ai.Features.v1.Ai.Extensions;

public sealed class AiExtensionService(
    AiDbContext db,
    AiExtensionCatalog catalog,
    TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async ValueTask<IReadOnlyList<AiExtensionDto>> ListAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, AiExtensionState> states = await db.AiExtensionStates.AsNoTracking()
            .ToDictionaryAsync(x => x.ExtensionId, StringComparer.OrdinalIgnoreCase, cancellationToken)
            .ConfigureAwait(false);
        return catalog.GetAll().Select(x => Map(x, states.GetValueOrDefault(x.Manifest.Id))).ToArray();
    }

    public async ValueTask<AiExtensionDto> SetEnabledAsync(
        string extensionId, bool enabled, CancellationToken cancellationToken)
    {
        AiExtensionDefinition? extension = catalog.Get(extensionId)
            ?? throw new NotFoundException($"AI extension '{extensionId}' was not found.")
                .Localized<AiResources>("Ai.ExtensionNotFound", extensionId);

        AiExtensionState? state = await db.AiExtensionStates
            .SingleOrDefaultAsync(x => x.ExtensionId == extension.Manifest.Id, cancellationToken)
            .ConfigureAwait(false);
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        if (state is null)
        {
            db.AiExtensionStates.Add(AiExtensionState.Create(extension.Manifest.Id, enabled, now));
        }
        else
        {
            state.SetEnabled(enabled, now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new CustomException(
                "The AI extension state was changed by another operator.",
                (IEnumerable<string>?)null,
                System.Net.HttpStatusCode.Conflict)
                .Localized<AiResources>("Ai.ExtensionStateConflict");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_AiExtensionStates_ExtensionId",
        })
        {
            throw new CustomException(
                "The AI extension state was changed by another operator.",
                (IEnumerable<string>?)null,
                System.Net.HttpStatusCode.Conflict)
                .Localized<AiResources>("Ai.ExtensionStateConflict");
        }

        return Map(extension, state ?? await db.AiExtensionStates.AsNoTracking()
            .SingleAsync(x => x.ExtensionId == extension.Manifest.Id, cancellationToken)
            .ConfigureAwait(false));
    }

    private AiExtensionDto Map(AiExtensionDefinition extension, AiExtensionState? state)
    {
        AiExtensionManifest manifest = extension.Manifest;
        bool enabled = catalog.IsEnabled && (state?.Enabled ?? manifest.EnabledByDefault);
        return new AiExtensionDto(
            manifest.Id,
            manifest.Name,
            manifest.Version,
            manifest.Description,
            enabled,
            true,
            extension.Fingerprint,
            manifest.Capabilities.Select(Map).ToArray(),
            state?.UpdatedAtUtc);
    }

    private static AiExtensionCapabilityDto Map(AiCapabilityContract contract) => new(
        contract.Id,
        contract.Kind,
        [.. contract.Triggers.FileExtensions, .. contract.Triggers.MimeTypes, .. contract.Triggers.Intents],
        contract.Inputs.Select(x => $"{x.Name} ({x.Type}; {(x.Required ? "required" : "optional")})").ToArray(),
        contract.Outputs.Select(x => $"{x.Type} -> {x.Destination}").ToArray(),
        [$"{contract.Environment.Execution}/{contract.Environment.Runtime}", .. contract.Environment.Packages, contract.Environment.Network],
        contract.Permissions.ToArray(),
        contract.Tools.ToArray(),
        contract.Skill,
        contract.Scripts.ToArray(),
        contract.Steps.ToArray(),
        contract.Validation.ToArray(),
        JsonSerializer.Serialize(contract.Recovery, Json),
        JsonSerializer.Serialize(contract.Autonomy, Json));
}
