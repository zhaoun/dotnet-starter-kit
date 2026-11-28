using System.Globalization;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.RuntimeSettings;
using FSH.Modules.Ai.Platform.Data;
using FSH.Modules.Ai.Platform.Domain;
using FSH.Modules.Ai.Platform.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;

public sealed class AiOperatorSettingsService(
    AiPlatformDbContext db,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<AiOperatorSettingsService> logger) : IAiRuntimeSettingsProvider
{
    public const string MaxIterationsKey = "ai.max-iterations";

    public async ValueTask<AiOperatorSettingsDto> GetAsync(CancellationToken cancellationToken)
    {
        AiPlatformSetting? setting = await FindAsync(cancellationToken).ConfigureAwait(false);
        int configuredDefault = ReadConfiguredDefault();
        int effective = ReadEffective(setting, configuredDefault);
        return new AiOperatorSettingsDto(
            effective,
            configuredDefault,
            setting is not null,
            AiRuntimeSettingsLimits.MinimumIterations,
            AiRuntimeSettingsLimits.MaximumIterations,
            setting?.UpdatedAtUtc);
    }

    public async ValueTask<AiOperatorSettingsDto> SetAsync(int? maxIterations, CancellationToken cancellationToken)
    {
        AiPlatformSetting? setting = await db.Settings
            .SingleOrDefaultAsync(s => s.Key == MaxIterationsKey, cancellationToken)
            .ConfigureAwait(false);
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;

        if (maxIterations is null)
        {
            if (setting is not null)
            {
                db.Settings.Remove(setting);
            }
        }
        else
        {
            string value = maxIterations.Value.ToString(CultureInfo.InvariantCulture);
            if (setting is null)
            {
                db.Settings.Add(AiPlatformSetting.Create(MaxIterationsKey, value, now));
            }
            else
            {
                setting.Update(value, now);
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new CustomException(
                "The AI settings were changed by another operator.",
                (IEnumerable<string>?)null,
                System.Net.HttpStatusCode.Conflict)
                .Localized<AiPlatformResources>("Ai.SettingsConflict");
        }

        return await GetAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<int> GetMaxIterationsAsync(CancellationToken cancellationToken = default)
    {
        AiPlatformSetting? setting = await FindAsync(cancellationToken).ConfigureAwait(false);
        return ReadEffective(setting, ReadConfiguredDefault());
    }

    private async ValueTask<AiPlatformSetting?> FindAsync(CancellationToken cancellationToken) =>
        await db.Settings.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Key == MaxIterationsKey, cancellationToken)
            .ConfigureAwait(false);

    private int ReadConfiguredDefault() =>
        int.TryParse(configuration["Ai:MaxIterations"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : AiRuntimeSettingsLimits.DefaultIterations;

    private int ReadEffective(AiPlatformSetting? setting, int configuredDefault)
    {
        if (setting is null)
        {
            return configuredDefault;
        }

        if (int.TryParse(setting.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            && value >= AiRuntimeSettingsLimits.MinimumIterations
            && value <= AiRuntimeSettingsLimits.MaximumIterations)
        {
            return value;
        }

        logger.LogWarning("Ignoring invalid persisted AI setting {Key}={Value}", setting.Key, setting.Value);
        return configuredDefault;
    }
}
