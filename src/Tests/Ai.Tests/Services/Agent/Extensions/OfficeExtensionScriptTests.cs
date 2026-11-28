using System.Diagnostics;
using System.Text.Json;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Services.Agent.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Ai.Tests.Services.Agent.Extensions;

public sealed class OfficeExtensionScriptTests
{
    [Fact]
    public async Task Excel_Script_Should_Create_Edit_Format_And_Reopen_A_Workbook()
    {
        EnsurePythonModules("openpyxl");
        string root = NewWorkspace();
        try
        {
            string script = ScriptPath("excel", "excel-edit", "edit_excel.py");
            string operations = Path.Combine(root, "operations.json");
            await File.WriteAllTextAsync(operations, """
                {
                  "operations": [
                    {"op":"create_sheet","name":"Summary"},
                    {"op":"set_cells","sheet":"Summary","cells":{"A1":"Metric","B1":"Value","A2":"Revenue","B2":120000,"A3":"Growth","B3":"=B2/100000"}},
                    {"op":"append_rows","sheet":"Summary","rows":[["Margin","=B2*0.3"]]},
                    {"op":"format_cells","sheet":"Summary","range":"A1:B1","format":{"bold":true,"fill_color":"1F4E78","font_color":"FFFFFF"}},
                    {"op":"set_column_widths","sheet":"Summary","widths":{"A":18,"B":16}}
                  ]
                }
                """, TestContext.Current.CancellationToken);

            PythonResult result = await RunPython(root, script, "-", "output.xlsx", "operations.json");

            result.ExitCode.ShouldBe(0, result.StandardError);
            using (JsonDocument document = JsonDocument.Parse(result.StandardOutput))
            {
                document.RootElement.GetProperty("ok").GetBoolean().ShouldBeTrue();
                document.RootElement.GetProperty("sheets").GetInt32().ShouldBe(2);
            }

            PythonResult verification = await RunPython(root, "-c", """
                from openpyxl import load_workbook
                workbook = load_workbook("output.xlsx", data_only=False)
                sheet = workbook["Summary"]
                assert sheet["A1"].value == "Metric"
                assert sheet["B2"].value == 120000
                assert sheet["B3"].value == "=B2/100000"
                assert sheet["A4"].value == "Margin"
                assert sheet["A1"].font.bold is True
                print("ok")
                """);
            verification.ExitCode.ShouldBe(0, verification.StandardError);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PowerPoint_Script_Should_Create_Edit_And_Reopen_A_Presentation()
    {
        EnsurePythonModules("pptx");
        string root = NewWorkspace();
        try
        {
            string script = ScriptPath("powerpoint", "powerpoint-edit", "edit_powerpoint.py");
            string operations = Path.Combine(root, "operations.json");
            await File.WriteAllTextAsync(operations, """
                {
                  "operations": [
                    {"op":"add_slide","layout":"Title Slide","title":"Quarterly Review","subtitle":"Results and next steps"},
                    {"op":"add_slide","layout":"Title and Content","title":"Highlights","bullets":["Revenue grew 12%","Margin improved","Expansion continues"]},
                    {"op":"set_title","slide":2,"text":"Key Highlights"}
                  ]
                }
                """, TestContext.Current.CancellationToken);

            PythonResult result = await RunPython(root, script, "-", "output.pptx", "operations.json");

            result.ExitCode.ShouldBe(0, result.StandardError);
            using (JsonDocument document = JsonDocument.Parse(result.StandardOutput))
            {
                document.RootElement.GetProperty("ok").GetBoolean().ShouldBeTrue();
                document.RootElement.GetProperty("slides").GetInt32().ShouldBe(2);
            }

            PythonResult verification = await RunPython(root, "-c", """
                from pptx import Presentation
                presentation = Presentation("output.pptx")
                assert len(presentation.slides) == 2
                assert presentation.slides[0].shapes.title.text == "Quarterly Review"
                assert presentation.slides[1].shapes.title.text == "Key Highlights"
                body = next(shape.text for shape in presentation.slides[1].shapes if getattr(shape, "has_text_frame", False) and shape != presentation.slides[1].shapes.title)
                assert "Revenue grew 12%" in body
                print("ok")
                """);
            verification.ExitCode.ShouldBe(0, verification.StandardError);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string ScriptPath(string extensionId, string skillName, string scriptName)
    {
        AiExtensionCatalog catalog = new(Options.Create(new AiOptions()), NullLogger<AiExtensionCatalog>.Instance);
        AiExtensionDefinition extension = catalog.Get(extensionId).ShouldNotBeNull();
        return Path.Combine(extension.RootPath, "skills", skillName, "scripts", scriptName);
    }

    private static string NewWorkspace()
    {
        string root = Path.Combine(Path.GetTempPath(), $"fsh-office-script-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void EnsurePythonModules(params string[] modules)
    {
        PythonResult result = RunPython(Path.GetTempPath(), "-c", $"import {string.Join(',', modules)}").GetAwaiter().GetResult();
        if (result.ExitCode != 0)
        {
            Assert.Skip($"Python modules are required: {string.Join(", ", modules)}");
        }
    }

    private static async Task<PythonResult> RunPython(string workingDirectory, params string[] arguments)
    {
        ProcessStartInfo startInfo = new(OperatingSystem.IsWindows() ? "python" : "python3")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Python could not be started.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return new PythonResult(process.ExitCode, await stdout, await stderr);
    }

    private sealed record PythonResult(int ExitCode, string StandardOutput, string StandardError);
}
