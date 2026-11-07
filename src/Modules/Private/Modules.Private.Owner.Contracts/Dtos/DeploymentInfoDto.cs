namespace FSH.Modules.Private.Owner.Contracts.Dtos;

/// <summary>
/// What this installation actually is and how it is wired. Every field is a non-secret: credential
/// presence is reported as a boolean, never as a value, because this payload is rendered in a browser
/// and recorded in the audit trail.
/// </summary>
/// <param name="ProductVersion">Assembly version of the running host.</param>
/// <param name="InformationalVersion">Including the source commit when the build carried SourceLink metadata.</param>
/// <param name="RuntimeVersion">The .NET version executing, so an unsupported-runtime report is unambiguous.</param>
/// <param name="OperatingSystem">OS caption + build, for support tickets filed from air-gapped sites.</param>
/// <param name="DatabaseProvider">Value of <c>DatabaseOptions:Provider</c>.</param>
/// <param name="DatabaseName">Database name parsed out of the connection string; no credentials.</param>
/// <param name="CoreMigrationsAssembly">The migrations assembly the shared contexts resolve to.</param>
/// <param name="SmtpConfigured">True when a host and a username are present; the password is never returned.</param>
/// <param name="MailFrom">Configured sender address, which is user-facing in every notification e-mail.</param>
/// <param name="StorageProvider">Value of <c>Storage:Provider</c> (case-preserved from configuration).</param>
/// <param name="StorageBucket">Configured bucket name.</param>
/// <param name="StorageCredentialsConfigured">True when both keys are present; the keys are never returned.</param>
/// <param name="RedisConfigured">True when <c>CachingOptions:Redis</c> is set.</param>
/// <param name="LicenseEndpoint">Where the Owner UI reads the license from — kept as a literal so the
/// console does not need a second service-discovery step.</param>
public sealed record DeploymentInfoDto(
    string ProductVersion,
    string InformationalVersion,
    string RuntimeVersion,
    string OperatingSystem,
    string DatabaseProvider,
    string? DatabaseName,
    string CoreMigrationsAssembly,
    bool SmtpConfigured,
    string? MailFrom,
    string? StorageProvider,
    string? StorageBucket,
    bool StorageCredentialsConfigured,
    bool RedisConfigured,
    string LicenseEndpoint);
