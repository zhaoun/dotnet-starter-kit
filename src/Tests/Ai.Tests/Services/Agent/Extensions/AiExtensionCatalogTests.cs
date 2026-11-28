using System.Text.RegularExpressions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Services.Agent.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Services.Agent.Extensions;

public sealed class AiExtensionCatalogTests
{
    private const string WordId = "word";

    [Fact]
    public void Get_Should_Discover_Word_With_A_Complete_Contract_And_Stable_Fingerprint()
    {
        // Arrange
        AiExtensionCatalog first = CreateCatalog();
        AiExtensionCatalog second = CreateCatalog();

        // Act
        AiExtensionDefinition? extension = first.Get(WordId);
        AiExtensionDefinition? reloaded = second.Get(WordId);

        // Assert
        extension.ShouldNotBeNull();
        reloaded.ShouldNotBeNull();
        extension.Manifest.Id.ShouldBe(WordId);
        extension.Manifest.Name.ShouldBe("Word");
        extension.Manifest.Version.ShouldBe("1.0.0");
        extension.Manifest.Description.ShouldNotBeNullOrWhiteSpace();
        extension.Manifest.EnabledByDefault.ShouldBeTrue();
        Regex.IsMatch(extension.Fingerprint, "^[0-9a-f]{64}$").ShouldBeTrue();
        extension.Fingerprint.ShouldBe(reloaded.Fingerprint);
        extension.RootPath.ShouldBe(reloaded.RootPath);

        AiCapabilityContract capability = extension.Manifest.Capabilities.ShouldHaveSingleItem();
        capability.Id.ShouldBe("word-edit");
        capability.Kind.ShouldBe("word");
        capability.Triggers.FileExtensions.ShouldBe([".docx"]);
        capability.Triggers.MimeTypes.ShouldBe([
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ]);
        capability.Triggers.Intents.ShouldContain("edit word");
        capability.Inputs.Select(x => x.Name).ShouldBe(["source", "operations"]);
        capability.Inputs.All(x => x.Required && !string.IsNullOrWhiteSpace(x.Type)).ShouldBeTrue();
        capability.Outputs.ShouldHaveSingleItem().ShouldBe(new AiCapabilityOutput("docx", "project-files", true));
        capability.Environment.Execution.ShouldBe("sandbox");
        capability.Environment.Runtime.ShouldBe("python3");
        capability.Environment.Packages.ShouldBe(["python-docx"]);
        capability.Environment.Network.ShouldBe("not-required");
        capability.Permissions.ShouldBe(["Permissions.Files.Upload"]);
        capability.Tools.ShouldBe(["read_file", "run_skill_script", "save_artifact"]);
        capability.Skill.ShouldBe("skills/word-edit");
        capability.Scripts.ShouldBe(["skills/word-edit/scripts/edit_word.py"]);
        capability.Steps.ShouldNotBeEmpty();
        capability.Validation.ShouldNotBeEmpty();
        capability.Recovery.ShouldBe(new AiCapabilityRecovery("execute_script", 1, true));
        capability.Autonomy.AllowDeviation.ShouldBeTrue();
        capability.Autonomy.AllowedDeviations.ShouldNotBeEmpty();
        capability.Autonomy.ForbiddenDeviations.ShouldContain("export without approval");
        capability.Autonomy.ForbiddenDeviations.ShouldContain("access outside workspace");

        string skillDirectory = Path.Combine(extension.RootPath, capability.Skill);
        File.Exists(Path.Combine(skillDirectory, "SKILL.md")).ShouldBeTrue();
        File.Exists(Path.Combine(extension.RootPath, capability.Scripts.Single())).ShouldBeTrue();
    }

    [Fact]
    public void Runtime_Should_Expose_Word_Tools_And_Routing_Boundaries()
    {
        // Arrange
        AiExtensionDefinition extension = CreateCatalog().Get(WordId).ShouldNotBeNull();

        // Act
        IReadOnlyList<string> toolIds = AiExtensionRuntime.ToolIds([extension]);
        string instructions = AiExtensionRuntime.RoutingInstructions([extension]);

        // Assert
        toolIds.ShouldBe(["read_file", "run_skill_script", "save_artifact"]);
        instructions.ShouldContain("word/word-edit (word)");
        instructions.ShouldContain("triggers: .docx, application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        instructions.ShouldContain("edit word");
        instructions.ShouldContain("tools: read_file, run_skill_script, save_artifact");
        instructions.ShouldContain("validation: output is a valid ZIP/DOCX");
        instructions.ShouldContain("word/document.xml exists");
        instructions.ShouldContain("recovery: fallback=execute_script, retries=1, preserveOriginal=True");
        instructions.ShouldContain("autonomy: deviation=True");
        instructions.ShouldContain("forbidden=write_file for binary Word content,export without approval,access outside workspace");
    }

    [Theory]
    [InlineData("excel", "Excel", "excel-edit", "excel", ".xlsx", "openpyxl,lxml", "edit_excel.py", "xl/workbook.xml")]
    [InlineData("powerpoint", "PowerPoint", "powerpoint-edit", "powerpoint", ".pptx", "python-pptx,Pillow,lxml", "edit_powerpoint.py", "ppt/presentation.xml")]
    public void Get_Should_Discover_Excel_And_Powerpoint_With_Complete_Contracts(
        string id,
        string name,
        string capabilityId,
        string kind,
        string extension,
        string packages,
        string script,
        string packageEntry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packages);
        AiExtensionDefinition definition = CreateCatalog().Get(id).ShouldNotBeNull();

        definition.Manifest.Id.ShouldBe(id);
        definition.Manifest.Name.ShouldBe(name);
        definition.Manifest.EnabledByDefault.ShouldBeTrue();
        Regex.IsMatch(definition.Fingerprint, "^[0-9a-f]{64}$").ShouldBeTrue();
        AiCapabilityContract capability = definition.Manifest.Capabilities.ShouldHaveSingleItem();
        capability.Id.ShouldBe(capabilityId);
        capability.Kind.ShouldBe(kind);
        capability.Triggers.FileExtensions.ShouldBe([extension]);
        capability.Environment.Packages.ShouldBe(packages.Split(','));
        capability.Permissions.ShouldBe(["Permissions.Files.Upload"]);
        capability.Tools.ShouldBe(["read_file", "run_skill_script", "save_artifact"]);
        capability.Skill.ShouldBe($"skills/{capabilityId}");
        capability.Scripts.ShouldBe([$"skills/{capabilityId}/scripts/{script}"]);
        capability.Validation.Any(value => value.Contains(packageEntry, StringComparison.Ordinal)).ShouldBeTrue();
        File.Exists(Path.Combine(definition.RootPath, capability.Skill, "SKILL.md")).ShouldBeTrue();
        File.Exists(Path.Combine(definition.RootPath, capability.Scripts.Single())).ShouldBeTrue();

        string instructions = AiExtensionRuntime.RoutingInstructions([definition]);
        instructions.ShouldContain($"{id}/{capabilityId} ({kind})");
        instructions.ShouldContain(extension);
        instructions.ShouldContain("save_artifact");
    }

    private static AiExtensionCatalog CreateCatalog() =>
        new(Options.Create(new AiOptions()), NullLogger<AiExtensionCatalog>.Instance);
}
