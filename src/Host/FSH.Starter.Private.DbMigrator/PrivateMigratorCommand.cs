namespace FSH.Starter.Private.DbMigrator;

/// <summary>
/// The private installer's argument surface. Kept separate from <c>Program.cs</c> and tested for the one
/// thing that is easy to get wrong in a one-shot installer: an unrecognised token must fail loudly rather
/// than be ignored, because an ignored flag means an installation that looks done and is not.
/// </summary>
internal static class PrivateMigratorCommand
{
    public const string HelpText =
        """
        FSH.Starter.Private.DbMigrator — installs and upgrades a single-tenant private deployment.

          apply                 Apply core migrations for the catalog and the fixed tenant, then seed
                                roles (Owner/User), system groups and the bootstrap owner. (default)
          list-pending          Print pending core migrations per scope and change nothing.
          seed                  Re-run seeding only (roles/groups/owner); no schema changes.

          --tenant <id>             Override PrivateOptions:TenantIdentifier for this run.
          --owner-email <address>   Admin e-mail of the fixed tenant; falls back to PrivateOptions:OwnerEmail.
          --owner-password <pwd>    Bootstrap owner password for this run (feeds Seed:DefaultAdminPassword).
          --catalog-only            Stop after the tenant catalog scope.
          --help, -h, ?             Show this text.

        There is no seed-demo verb: a customer installation must never contain sample tenants or content.
        """;

    public static CliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var verb = "apply";
        string? tenant = null;
        string? ownerEmail = null;
        string? ownerPassword = null;
        var catalogOnly = false;
        var help = false;

        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            switch (arg)
            {
                case "apply" or "seed" or "list-pending":
                    verb = arg;
                    break;
                case "--catalog-only":
                    catalogOnly = true;
                    break;
                case "--help" or "-h" or "?":
                    help = true;
                    break;
                case "--tenant":
                    tenant = ReadValue(args, ref index, arg);
                    break;
                case "--owner-email":
                    ownerEmail = ReadValue(args, ref index, arg);
                    break;
                case "--owner-password":
                    ownerPassword = ReadValue(args, ref index, arg);
                    break;
                default:
                    throw new ArgumentException(
                        $"Unrecognised argument '{arg}'. Run with --help for the accepted verbs and flags.");
            }
        }

        return new CliOptions(verb, tenant, ownerEmail, ownerPassword, catalogOnly, help);
    }

    private static string ReadValue(string[] args, ref int index, string name)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"'{name}' requires a value.");
        }

        // Advancing the caller's index is the point: the value must not then be read again as a token.
        index = index + 1;
        return args[index];
    }
}

/// <param name="Verb">One of <c>apply</c>, <c>seed</c>, <c>list-pending</c>.</param>
/// <param name="Tenant">Optional override of <c>PrivateOptions:TenantIdentifier</c>.</param>
/// <param name="OwnerEmail">Admin e-mail of the fixed tenant; also the login name of the bootstrap owner.</param>
/// <param name="OwnerPassword">Bootstrap password for this run. Never persisted by the migrator.</param>
/// <param name="CatalogOnly">Stop after the tenant-catalog scope.</param>
/// <param name="HelpRequested">Print <c>HelpText</c> and exit without touching anything.</param>
internal sealed record CliOptions(
    string Verb,
    string? Tenant,
    string? OwnerEmail,
    string? OwnerPassword,
    bool CatalogOnly,
    bool HelpRequested);
