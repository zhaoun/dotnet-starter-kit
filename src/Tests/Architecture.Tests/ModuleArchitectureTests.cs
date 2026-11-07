using Shouldly;
using System.Xml.Linq;
using Xunit;

namespace Architecture.Tests;

public class ModuleArchitectureTests
{
    [Fact]
    public void Modules_Should_Not_Depend_On_Other_Modules()
    {
        string solutionRoot = GetSolutionRoot();
        string modulesRoot = Path.Combine(solutionRoot, "src", "Modules");

        var runtimeProjects = Directory
            .GetFiles(modulesRoot, "Modules.*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains(".Contracts", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        runtimeProjects.Length.ShouldBeGreaterThan(0);

        foreach (string projectPath in runtimeProjects)
        {
            string currentName = Path.GetFileNameWithoutExtension(projectPath);

            var document = XDocument.Load(projectPath);
            var references = document
                .Descendants("ProjectReference")
                .Select(x => (string?)x.Attribute("Include") ?? string.Empty)
                .Where(include => include.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            foreach (string include in references)
            {
                string referencedName = Path.GetFileNameWithoutExtension(include);

                bool isModuleRuntime = referencedName.StartsWith("Modules.", StringComparison.OrdinalIgnoreCase)
                                       && !referencedName.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase);

                if (!isModuleRuntime)
                {
                    continue;
                }

                bool isSameBoundedContext = string.Equals(
                    BoundedContextOf(referencedName),
                    BoundedContextOf(currentName),
                    StringComparison.OrdinalIgnoreCase);
                isSameBoundedContext.ShouldBeTrue(
                    $"Module runtime project '{currentName}' must not reference another bounded context's runtime project '{referencedName}'. " +
                    "Only contracts or building block projects are allowed across a bounded-context boundary.");
            }
        }
    }

    /// <summary>
    /// A bounded context may be split into a core half (<c>Modules.X</c>) and a platform half
    /// (<c>Modules.X.Management</c> / <c>Modules.X.Platform</c>) so an on-prem host can omit the vendor
    /// control plane from its binaries entirely. Those halves deliberately share one DbContext, one
    /// domain model and one localization catalog, so they may reference each other. This rule protects
    /// the boundary BETWEEN contexts, never a split within one — hence comparing the context segment
    /// (<c>Multitenancy</c>) instead of the whole project name.
    /// </summary>
    private static string BoundedContextOf(string projectName)
    {
        const string Prefix = "Modules.";

        if (!projectName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return projectName;
        }

        string remainder = projectName[Prefix.Length..];
        int separator = remainder.IndexOf('.', StringComparison.Ordinal);

        return separator < 0 ? remainder : remainder[..separator];
    }

    private static string GetSolutionRoot()
    {
        // Start at current directory and walk up until we find `src`.
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());

        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new InvalidOperationException("Unable to locate solution root containing 'src' folder.");
        }

        return directory.FullName;
    }
}