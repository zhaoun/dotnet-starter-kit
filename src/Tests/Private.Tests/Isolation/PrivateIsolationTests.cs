using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace Private.Tests.Isolation;

/// <summary>
/// The isolation claims of the private edition, turned into checks that need no database and no Docker.
///
/// <para>
/// They read <c>.csproj</c> files and source text rather than a running process on purpose: the guarantee
/// is that the vendor control plane is <em>not compiled into</em> the private artifact. A runtime switch or
/// a permission check could be misconfigured or bypassed; an absent assembly reference cannot. The same
/// source-of-truth argument is why <c>FSH.Private.slnx</c> is asserted not to list the platform projects.
/// </para>
/// </summary>
public static class PrivateIsolationTests
{
    private static readonly string[] PlatformProjectNames =
    [
        "Modules.Billing",
        "Modules.Billing.Contracts",
        "Modules.Multitenancy.Management",
        "Modules.Identity.Management",
        "Modules.Notifications.Platform",
        "Modules.Ai.Platform",
        "FSH.Platform.Migrations.PostgreSQL",
    ];

    private static readonly string[] PrivateProjectPaths =
    [
        "src/Host/FSH.Starter.Private.Api/FSH.Starter.Private.Api.csproj",
        "src/Host/FSH.Starter.Private.DbMigrator/FSH.Starter.Private.DbMigrator.csproj",
        "src/Modules/Private/Modules.Private.Licensing/Modules.Private.Licensing.csproj",
        "src/Modules/Private/Modules.Private.Licensing.Contracts/Modules.Private.Licensing.Contracts.csproj",
        "src/Modules/Private/Modules.Private.Owner/Modules.Private.Owner.csproj",
        "src/Modules/Private/Modules.Private.Owner.Contracts/Modules.Private.Owner.Contracts.csproj",
    ];

    [Fact]
    public static void PrivateProjects_Should_NotReferenceAnyPlatformProject()
    {
        var root = RepositoryRoot.Find();
        var violations = new List<string>();

        foreach (var relativePath in PrivateProjectPaths)
        {
            var projectPath = Path.Combine(root, relativePath);
            File.Exists(projectPath).ShouldBeTrue(
                $"expected the private edition to contain {relativePath}; if it moved, update this list rather than deleting the check");

            var referenced = ReferencedProjectNames(projectPath);

            foreach (var platform in PlatformProjectNames)
            {
                if (referenced.Contains(platform, StringComparer.OrdinalIgnoreCase))
                {
                    violations.Add($"{relativePath} -> {platform}");
                }
            }
        }

        violations.ShouldBeEmpty(
            "the private edition must not reference SaaS-only projects; a reference compiles the vendor control plane into the artifact we ship");
    }

    [Fact]
    public static void PrivateSolution_Should_NotListPlatformProjects()
    {
        var root = RepositoryRoot.Find();
        var projects = XDocument.Load(Path.Combine(root, "src/FSH.Private.slnx"))
            .Descendants("Project")
            .Select(x => Path.GetFileNameWithoutExtension((string?)x.Attribute("Path") ?? string.Empty))
            .ToArray();

        // Only <Project Path> entries are judged: the solution's header comment names the excluded
        // assemblies on purpose, and grepping comments would turn a documentation asset into a build failure.
        foreach (var platform in PlatformProjectNames)
        {
            projects.Contains(platform, StringComparer.OrdinalIgnoreCase).ShouldBeFalse(
                $"{platform} is SaaS-only; listing it in FSH.Private.slnx compiles it into the private artifact");
        }

        foreach (var required in new[] { "Modules.Private.Licensing", "Modules.Private.Owner", "FSH.Starter.Private.Api" })
        {
            projects.Contains(required, StringComparer.OrdinalIgnoreCase).ShouldBeTrue($"{required} must be in the private solution");
        }
    }

    [Fact]
    public static void NonBillingCoreModules_Should_NotReferenceBillingContracts()
    {
        var root = RepositoryRoot.Find();
        var modulesRoot = Path.Combine(root, "src/Modules");

        // The coupling this split exists to remove: a CORE module that reaches into Billing drags the
        // billing runtime into every private deployment. Billing itself, and the platform halves that are
        // allowed to depend on it, are excluded by name — those references are the point of the platform.
        var offenders = Directory
            .GetFiles(modulesRoot, "Modules.*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains(".Contracts", StringComparison.OrdinalIgnoreCase)
                           && !Path.GetFileNameWithoutExtension(path).StartsWith("Modules.Billing", StringComparison.OrdinalIgnoreCase)
                           && !path.Contains($"{Path.DirectorySeparatorChar}Modules.Multitenancy.Management{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                           && !path.Contains($"{Path.DirectorySeparatorChar}Modules.Notifications.Platform{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path => ReferencedProjectNames(path).Any(name => name.StartsWith("Modules.Billing", StringComparison.OrdinalIgnoreCase)))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .ToArray();

        offenders.ShouldBeEmpty(
            "only the platform halves may reference Billing.Contracts; a core module that does re-couples the planes");
    }

    /// <summary>
    /// A TEXTUAL TRIPWIRE, not a proof of offline behaviour. It catches someone pasting an HttpClient
    /// call into the license path, which is the realistic regression. It does not catch a determined
    /// bypass: an alias (`using Http = System.Net.Http.HttpClient`), `WebRequest`, `Dns`, or a socket
    /// opened through a referenced library all slip past a line scan. The actual guarantee comes from the
    /// module's reference graph (no Persistence/Storage/Eventing, nothing that opens a connection) plus
    /// the release-time artifact scan. Do not cite this test as evidence that the product cannot phone home.
    ///
    /// It also covers two distinct concerns in one pass — outbound reach (HttpClient/WebClient/sockets)
    /// and telemetry export (Otlp) — because both are ways a private installation could contact the vendor.
    /// </summary>
    [Fact]
    public static void PrivateModules_Should_NotReferenceOutboundHttpAbstractions()
    {
        var root = RepositoryRoot.Find();
        var sources = Directory.GetFiles(Path.Combine(root, "src/Modules/Private"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildArtifact(path))
            .ToArray();

        sources.Length.ShouldBeGreaterThan(0, "the private modules vanished from the tree; this check would otherwise assert nothing");

        var offenders = sources
            .SelectMany(path => File.ReadAllLines(path).Select((line, number) => (path, line, number)))
            // Comments are where the offline guarantee is *explained*, so scanning them would flag prose.
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                        && !x.line.TrimStart().StartsWith('*', StringComparison.Ordinal))
            .Where(x => x.line.Contains("HttpClient", StringComparison.Ordinal)
                        || x.line.Contains("IHttpClientFactory", StringComparison.Ordinal)
                        || x.line.Contains("WebClient", StringComparison.Ordinal)
                        || x.line.Contains("System.Net.Sockets", StringComparison.Ordinal)
                        || x.line.Contains("Otlp", StringComparison.Ordinal))
            .Select(x => $"{Path.GetRelativePath(root, x.path).Replace('\\', '/')}:{x.number + 1}")
            .ToArray();

        offenders.ShouldBeEmpty(
            "the license path must stay offline — this is a tripwire against the obvious regression, not a proof; see the remarks above");
    }

    [Fact]
    public static void PrivateHosts_Should_NameThePrivateSeedPolicyAndNotTheSaasOne()
    {
        var root = RepositoryRoot.Find();
        var violations = new List<string>();

        foreach (var relativePath in new[]
        {
            "src/Host/FSH.Starter.Private.Api/Program.cs",
            "src/Host/FSH.Starter.Private.DbMigrator/Program.cs",
        })
        {
            var source = File.ReadAllText(Path.Combine(root, relativePath));

            // Only the seed policy is checked here. Which platform modules a host *could* load is already
            // guaranteed by PrivateProjects_Should_NotReferenceAnyPlatformProject — an assembly that is
            // not referenced cannot be loaded — and grepping Program.cs for those module names would fail
            // on a comment that merely explains why they are absent. The seed policy is different: both
            // implementations live in an assembly the private host DOES reference, so only the host's own
            // registration line decides which one seeds the database.
            if (source.Contains("SaasIdentitySeedPolicy", StringComparison.Ordinal))
            {
                violations.Add($"{relativePath}: must not seed the SaaS role set");
            }

            if (!source.Contains("PrivateIdentitySeedPolicy", StringComparison.Ordinal))
            {
                violations.Add($"{relativePath}: must name the private seed policy explicitly");
            }
        }

        violations.ShouldBeEmpty();
    }

    [Fact]
    public static void CoreMigrations_Should_NotContainBilling()
    {
        var root = RepositoryRoot.Find();
        var coreMigrations = Path.Combine(root, "src/Host/FSH.Starter.Migrations.PostgreSQL");

        var leftovers = Directory
            .GetFileSystemEntries(coreMigrations, "*", SearchOption.AllDirectories)
            .Where(path => !IsBuildArtifact(path))
            .Where(path => Path.GetFileName(path).Contains("Billing", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .ToArray();

        // Billing migrations belong to FSH.Platform.Migrations.PostgreSQL, which the private edition does
        // not ship; anything left here would be applied to a customer database.
        leftovers.ShouldBeEmpty();

        // Deliberately no file count on the platform side: counting migrations would fail the next time
        // someone legitimately adds one, which is a Billing change and has nothing to do with isolation.
        Directory.Exists(Path.Combine(root, "src/Host/FSH.Platform.Migrations.PostgreSQL/Billing"))
            .ShouldBeTrue("the Billing migrations must have a home in the platform plane");
    }

    private static List<string> ReferencedProjectNames(string projectPath) =>
        XDocument.Load(projectPath)
            .Descendants("ProjectReference")
            .Select(x => (string?)x.Attribute("Include") ?? string.Empty)
            .Where(include => include.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(include => Path.GetFileNameWithoutExtension(include))
            .ToList();

    private static bool IsBuildArtifact(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    internal static class RepositoryRoot
    {
        /// <summary>
        /// Walks up to the directory containing <c>src</c>, the same way Architecture.Tests does, so the
        /// check runs from either a <c>bin</c> output folder or a source checkout.
        /// </summary>
        public static string Find()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);

            while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName
                ?? throw new InvalidOperationException($"Could not locate the repository root above {AppContext.BaseDirectory}.");
        }
    }
}
