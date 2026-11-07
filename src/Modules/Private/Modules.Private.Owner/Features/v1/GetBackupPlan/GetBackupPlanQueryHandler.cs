using FSH.Modules.Private.Owner.Contracts.Dtos;
using FSH.Modules.Private.Owner.Contracts.v1.GetBackupPlan;
using Mediator;
using Microsoft.Extensions.Options;
using System.Data.Common;

namespace FSH.Modules.Private.Owner.Features.v1.GetBackupPlan;

/// <summary>
/// Builds the dump/restore command lines from the live connection settings.
///
/// <para>
/// The application does not execute them. Bundling <c>pg_dump</c>/<c>psql</c> into the runtime image would
/// put a second, unauthenticated-by-the-app path to the database inside the artifact we ship to a
/// customer's network, and the same binary would then be able to drop a schema on a mistyped flag. An
/// operator with shell access already has the client tools wherever they are needed; an operator without
/// shell access should not be handed one through a browser.
/// </para>
/// </summary>
public sealed class GetBackupPlanQueryHandler(IOptions<FSH.Framework.Shared.Persistence.DatabaseOptions> databaseOptions)
    : IQueryHandler<GetBackupPlanQuery, BackupPlanDto>
{
    public ValueTask<BackupPlanDto> Handle(GetBackupPlanQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var db = databaseOptions.Value;
        var host = Read(db.ConnectionString, "Host") ?? "localhost";
        var port = Read(db.ConnectionString, "Port") ?? "5432";
        var database = Read(db.ConnectionString, "Database") ?? "fsh";
        var user = Read(db.ConnectionString, "Username") ?? Read(db.ConnectionString, "User Id") ?? "postgres";

        // libpq's compact form, with the password left out entirely: a command containing it would
        // persist in shell history, in the audit trail and in whatever ticket this text gets pasted into.
        var target = $"host={host} port={port} dbname={database} user={user}";
        var stamp = "<UTC-timestamp>";

        return ValueTask.FromResult(new BackupPlanDto(
            DumpCommand: $@"pg_dump --format=custom --no-owner --file=""fsh-{stamp}.dump"" ""{target}""",
            RestoreCommand: $@"pg_restore --clean --if-exists --no-owner --dbname=""{target}"" ""fsh-{stamp}.dump""",
            IntegrityCheckCommand: $@"sha256sum ""fsh-{stamp}.dump"", and record the digest with the archive",
            VerificationQueries:
            [
                @"SELECT count(*) FROM ""__EFMigrationsHistory"";",
                @"SELECT count(*) FROM identity.""Users"" u JOIN identity.""Roles"" r ON 1=1 WHERE r.""Name"" = 'Owner';",
                @"SELECT ""Id"", ""Name"", ""IsActive"" FROM tenant.""Tenants"";",
                @"SELECT count(*) FROM files.""FileAssets"";"
            ],
            Notes:
            [
                "Stop the API before restoring; a restore while the app is serving writes leaves the schema and the running build out of step.",
                "pg_dump / pg_restore are NOT shipped inside the application image on purpose — run them from wherever the PostgreSQL client tools already live, at the major version the server runs.",
                "Take the dump, then the sha256, then copy the archive off the box before declaring the backup done.",
                "pg_restore --clean --if-exists drops and recreates objects: verify the dump file name and the target database twice before pressing enter.",
                "After a restore, run the private DbMigrator (apply) so any migration the newer build expects is present, then start the API.",
                "The license lives in PrivateOptions:DataDirectory, not in the database — copy deployment-id.txt and license.json alongside the dump, or a restored box reports as unlicensed."
            ],
            ClientToolsIncluded: false));
    }

    private static string? Read(string? connectionString, string key)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        try
        {
            var parsed = new DbConnectionStringBuilder { ConnectionString = connectionString };
            return parsed.TryGetValue(key, out var value) ? value as string ?? value?.ToString() : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
