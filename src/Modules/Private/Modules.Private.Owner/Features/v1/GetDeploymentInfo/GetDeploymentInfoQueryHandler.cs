using System.Reflection;
using System.Runtime.InteropServices;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Private.Owner.Contracts.Dtos;
using FSH.Modules.Private.Owner.Contracts.v1.GetDeploymentInfo;
using Mediator;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Private.Owner.Features.v1.GetDeploymentInfo;

/// <summary>
/// Assembles the installation's identity and its effective wiring from configuration that is already
/// resolved. Read from <see cref="IConfiguration"/> rather than from each feature's options type on
/// purpose: the answer must describe what the deployment actually set, and reaching
/// <c>MailOptions</c>/<c>S3StorageOptions</c> here would mean referencing the Mailing and Storage
/// building blocks for four string lookups.
/// </summary>
public sealed class GetDeploymentInfoQueryHandler(
    IConfiguration configuration,
    IOptions<DatabaseOptions> databaseOptions)
    : IQueryHandler<GetDeploymentInfoQuery, DeploymentInfoDto>
{
    public ValueTask<DeploymentInfoDto> Handle(
        GetDeploymentInfoQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var entry = Assembly.GetEntryAssembly();
        var productVersion = entry?.GetName().Version?.ToString() ?? "unknown";

        // The informational version carries the source commit when the build embedded it, which is the
        // one piece of information that makes "which build is this air-gapped box actually running"
        // answerable without a shell.
        var informationalVersion = entry is null
            ? productVersion
            : entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? productVersion;

        var db = databaseOptions.Value;

        return ValueTask.FromResult(new DeploymentInfoDto(
            ProductVersion: productVersion,
            InformationalVersion: informationalVersion,
            RuntimeVersion: Environment.Version.ToString(),
            OperatingSystem: $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            DatabaseProvider: db.Provider,
            DatabaseName: ReadConnectionValue(db.ConnectionString, "Database"),
            CoreMigrationsAssembly: db.MigrationsAssembly,
            SmtpConfigured: IsSet("MailOptions:Smtp:Host") && IsSet("MailOptions:Smtp:UserName") && IsSet("MailOptions:Smtp:Password"),
            MailFrom: configuration["MailOptions:From"],
            StorageProvider: configuration["Storage:Provider"],
            StorageBucket: configuration["Storage:S3:Bucket"],
            StorageCredentialsConfigured: IsSet("Storage:S3:AccessKey") && IsSet("Storage:S3:SecretKey"),
            RedisConfigured: IsSet("CachingOptions:Redis"),
            LicenseEndpoint: "/api/v1/licensing"));
    }

    private bool IsSet(string key) => !string.IsNullOrWhiteSpace(configuration[key]);

    /// <summary>
    /// Pulls one key out of a ADO.NET connection string without naming a provider. Only the non-secret
    /// keys are ever read back, and <c>Password</c> is never returned by this handler — a screenshot of
    /// the Owner console must be safe to attach to a support ticket.
    /// </summary>
    private static string? ReadConnectionValue(string? connectionString, string key)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        try
        {
            var parsed = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
            return parsed.TryGetValue(key, out var value) ? value as string ?? value?.ToString() : null;
        }
        catch (ArgumentException)
        {
            // A malformed connection string is reported by the health checks and by startup validation;
            // diagnostics must not be the place that throws on it.
            return null;
        }
    }
}
