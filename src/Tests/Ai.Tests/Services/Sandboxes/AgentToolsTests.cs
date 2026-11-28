using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Agent;
using FSH.Modules.Ai.Services.Agent.Extensions;
using FSH.Modules.Ai.Services.Agent.Tools;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using FSH.Modules.Files.Contracts.Authorization;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using FSH.Modules.Identity.Contracts.Services;
using Mediator;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services.Sandboxes;

/// <summary>
/// The tools now run in a leased sandbox that outlives the call. These pin the two properties that
/// makes worth: a second call reuses the same sandbox, and every call is metered and marks the lease
/// as still in use — which is what the renewal job reads.
/// </summary>
public sealed class AgentToolsTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public void Create_Should_Return_Only_Core_Tools_With_WriteFile_Gated_When_No_Extension_Tools()
    {
        // write_file is the one that produces a durable artifact, so it is the one a human must approve.
        using AiDbContext db = _harness.CreateContext();
        AgentTools tools = BuildTools(db, Settings());

        IReadOnlyList<AITool> created = tools.Create([]);

        created.Select(t => t.Name).ShouldBe(["read_file", "execute_script", "write_file"]);
        created[0].ShouldNotBeOfType<ApprovalRequiredAIFunction>();
        created[1].ShouldNotBeOfType<ApprovalRequiredAIFunction>();
        created[2].ShouldBeOfType<ApprovalRequiredAIFunction>();
        created[2].Description.ShouldContain("plain-text");
        created[2].Description.ShouldContain(".docx");
        created[2].Description.ShouldContain("Do not use");
    }

    [Fact]
    public void Create_Should_Add_Approval_Gated_SaveArtifact_When_The_Extension_Enables_It()
    {
        // Arrange
        using AiDbContext db = _harness.CreateContext();
        AgentTools tools = BuildTools(db, Settings());

        // Act
        IReadOnlyList<AITool> created = tools.Create([AgentTools.SaveArtifactName]);

        // Assert
        created.Select(x => x.Name).ShouldBe([
            "read_file", "execute_script", "write_file", "save_artifact",
        ]);
        created[3].ShouldBeOfType<ApprovalRequiredAIFunction>();
        created[3].Description.ShouldContain("DOCX");
        created[3].Description.ShouldContain("inside the sandbox workspace");
        created[3].Description.ShouldContain("Approval follows the conversation mode");
    }

    [Fact]
    public void Create_Should_Not_Wrap_Durable_Tools_When_AutoApprove_Is_Enabled()
    {
        using AiDbContext db = _harness.CreateContext();
        AgentTools tools = BuildTools(db, Settings());

        IReadOnlyList<AITool> created = tools.Create([AgentTools.SaveArtifactName], autoApprove: true);

        created[2].ShouldNotBeOfType<ApprovalRequiredAIFunction>();
        created[3].ShouldNotBeOfType<ApprovalRequiredAIFunction>();
    }

    [Fact]
    public async Task A_Sandbox_Outage_Should_Degrade_To_A_Reportable_Message()
    {
        // A tool failure must not tear down a turn the caller already paid for; the model should see
        // the problem and answer for it. This is what keeps the run alive when the sandbox is down.
        await using AiDbContext db = _harness.CreateContext();
        AiOptions options = Settings();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(db, options, context, unreachable: true);

        AIFunction function = (AIFunction)tools.Create([])[1];
        AIFunctionArguments args = new() { ["script"] = "echo hi", ["language"] = "bash" };
        string result = (await function.InvokeAsync(args, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldStartWith("Sandbox unavailable");
    }

    [Fact]
    public async Task Two_Calls_In_One_Conversation_Should_Share_One_Sandbox()
    {
        // The whole point of the lease: a second turn must not pay for a second sandbox.
        await using AiDbContext db = _harness.CreateContext();
        AiOptions options = Settings();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        FakeLifecycle lifecycle = new();
        AgentTools tools = BuildTools(db, options, context, lifecycle: lifecycle);

        AIFunction function = (AIFunction)tools.Create([])[1];
        AIFunctionArguments args = new() { ["script"] = "echo hi", ["language"] = "bash" };
        await function.InvokeAsync(args, CancellationToken.None);
        await function.InvokeAsync(args, CancellationToken.None);

        List<AiSandboxLease> leases = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        leases.Count.ShouldBe(1);

        // Only one sandbox was ever created: the second call reused the lease.
        lifecycle.Started.ShouldBe(1);

        // Both calls are metered, and the lease is marked in use so renewal keeps it alive.
        (await db.AiSandboxInvocations.AsNoTracking().CountAsync()).ShouldBe(2);
        List<AiSandboxLease> now = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        now.Single().LastActivityAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_Command_Timeout_Should_Report_A_Timeout_Not_An_Outage()
    {
        // The sandbox is fine; the script ran long. The model must be able to tell the two apart,
        // and the run must still be metered.
        await using AiDbContext db = _harness.CreateContext();
        AiOptions options = Settings(commandTimeoutSeconds: 1);
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(db, options, context, http: new HangingExecutionFactory());

        AIFunction function = (AIFunction)tools.Create([])[1];
        AIFunctionArguments args = new() { ["script"] = "sleep 30", ["language"] = "bash" };
        string result = (await function.InvokeAsync(args, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldStartWith("Command timed out");
        (await db.AiSandboxInvocations.AsNoTracking().CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ReadFile_Should_Extract_Docx_Text_Inside_The_Sandbox()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid fileId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<GetFileMetadataQuery>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId,
                "User",
                null,
                "测试文件.docx",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                1024,
                Visibility.Private,
                FileAssetStatus.Available,
                0,
                DateTime.UtcNow,
                null));
        mediator.Send(Arg.Any<GetFileDownloadUrlQuery>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedDownloadResponse(
                new Uri("https://files.test/test.docx?response-content-disposition=attachment%3B%20filename%3D%22%E6%B5%8B%E8%AF%95.docx%22"),
                DateTimeOffset.UtcNow.AddMinutes(5)));
        CapturingFactory factory = new();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(db, Settings(), context, http: factory, mediator: mediator);

        AIFunction function = (AIFunction)tools.Create([])[0];
        AIFunctionArguments args = new() { ["fileId"] = fileId.ToString() };
        string readResult = (await function.InvokeAsync(args, CancellationToken.None))?.ToString() ?? string.Empty;

        readResult.ShouldContain($"Source fileId: {fileId}");

        string command = factory.LastCommand.ShouldNotBeNull();
        command.ShouldContain("timeout --signal=TERM --kill-after=5s 120s");
        string inner = UnwrapCommand(command);
        inner.ShouldContain("file.docx");
        inner.ShouldContain("python3");
        inner.ShouldContain(".agent_read_docx.py");
        inner.ShouldNotContain("head -c");
        inner.ShouldNotContain("curl");
        factory.LastUploadPath.ShouldBe("?path=%2Fhome%2Fuser%2Ffile.docx&username=user");
        factory.LastUploadBody.ShouldNotBeNull();
        factory.LastUploadBody.ShouldContain("docx-content");
        factory.LastDownloadUrl.ShouldNotBeNull();
        factory.LastDownloadUrl.ShouldContain("filename%3D%22%E6%B5%8B%E8%AF%95.docx%22");

        Match script = Regex.Match(
            inner,
            @"printf '%s' '([^']+)' \| base64 -d > '[^']*\.agent_read_docx\.py'");
        script.Success.ShouldBeTrue();
        string extracted = Encoding.UTF8.GetString(Convert.FromBase64String(script.Groups[1].Value));
        extracted.ShouldContain("zipfile.ZipFile");
        extracted.ShouldContain("word/document.xml");
        extracted.ShouldContain("<!DOCTYPE");
        extracted.ShouldContain("8 * 1024 * 1024");
    }

    [Theory]
    [InlineData("data.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".agent_read_xlsx.py", "from openpyxl import load_workbook", "xl/workbook.xml")]
    [InlineData("deck.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation", ".agent_read_pptx.py", "from pptx import Presentation", "ppt/presentation.xml")]
    public async Task ReadFile_Should_Extract_Structured_Office_Text_Inside_The_Sandbox(
        string fileName,
        string contentType,
        string scriptName,
        string expectedImport,
        string expectedEntry)
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid fileId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<GetFileMetadataQuery>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId,
                "User",
                null,
                fileName,
                contentType,
                1024,
                Visibility.Private,
                FileAssetStatus.Available,
                0,
                DateTime.UtcNow,
                null));
        mediator.Send(Arg.Any<GetFileDownloadUrlQuery>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedDownloadResponse(
                new Uri($"https://files.test/{fileName}"),
                DateTimeOffset.UtcNow.AddMinutes(5)));
        CapturingFactory factory = new();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(db, Settings(), context, http: factory, mediator: mediator);

        AIFunction function = (AIFunction)tools.Create([])[0];
        AIFunctionArguments args = new() { ["fileId"] = fileId.ToString() };
        string readResult = (await function.InvokeAsync(args, CancellationToken.None))?.ToString() ?? string.Empty;

        readResult.ShouldContain($"Source fileId: {fileId}");
        string inner = UnwrapCommand(factory.LastCommand.ShouldNotBeNull());
        inner.ShouldContain(scriptName);
        inner.ShouldNotContain("head -c");
        Match script = Regex.Match(
            inner,
            $@"printf '%s' '([^']+)' \| base64 -d > '[^']*{Regex.Escape(scriptName)}'");
        script.Success.ShouldBeTrue();
        string extracted = Encoding.UTF8.GetString(Convert.FromBase64String(script.Groups[1].Value));
        extracted.ShouldContain(expectedImport);
        extracted.ShouldContain(expectedEntry);
        extracted.ShouldContain("65536");
    }

    [Fact]
    public async Task WriteFile_Should_Download_From_Sandbox_And_Put_Through_The_Backend()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        Guid fileId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedUploadResponse(
                fileId,
                new Uri("https://files.test/upload"),
                new Dictionary<string, string> { ["Content-Type"] = "text/plain" },
                DateTimeOffset.UtcNow.AddMinutes(5)));
        mediator.Send(Arg.Any<FinalizeUploadCommand>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId,
                "User",
                null,
                "report.txt",
                "text/plain",
                5,
                Visibility.Private,
                FileAssetStatus.Available,
                0,
                DateTime.UtcNow,
                null));
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(
            db, Settings(), context, http: factory, mediator: mediator, users: users, currentUser: currentUser);

        ApprovalRequiredAIFunction approval = (ApprovalRequiredAIFunction)tools.Create([])[2];
        AIFunctionArguments args = new() { ["path"] = "report.txt", ["content"] = "hello" };
        string result = (await approval.InvokeAsync(args, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldStartWith("Saved 'report.txt'");
        factory.LastDownloadPath.ShouldBe("?path=%2Fhome%2Fuser%2Freport.txt&username=user");
        factory.LastPutBody.ShouldBe("hello");
        factory.LastPutContentType.ShouldBe("text/plain");
    }

    [Fact]
    public async Task WriteFile_Should_Update_The_Target_File_As_A_New_Version()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        Guid fileId = Guid.CreateVersion7();
        Guid revisionId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<GetFileMetadataQuery>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId, "User", null, "report.txt", "text/plain", 5, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null, CurrentVersionNumber: 1));
        mediator.Send(Arg.Any<RequestRevisionUploadUrlCommand>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedUploadResponse(
                fileId,
                new Uri("https://files.test/upload/revision"),
                new Dictionary<string, string> { ["Content-Type"] = "text/plain" },
                DateTimeOffset.UtcNow.AddMinutes(5),
                revisionId));
        mediator.Send(Arg.Any<FinalizeRevisionUploadCommand>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId, "User", null, "report.txt", "text/plain", 5, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null,
                CurrentRevisionId: revisionId, CurrentVersionNumber: 2));
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(
            db, Settings(), context, http: factory, mediator: mediator, users: users, currentUser: currentUser);
        ApprovalRequiredAIFunction function = (ApprovalRequiredAIFunction)tools.Create([])[2];

        string result = (await function.InvokeAsync(new AIFunctionArguments
        {
            ["path"] = "working.txt",
            ["content"] = "hello",
            ["fileId"] = fileId.ToString(),
        }, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldContain("report.txt");
        result.ShouldContain(fileId.ToString());
        result.ShouldContain("version 2");
        await mediator.Received(1).Send(
            new RequestRevisionUploadUrlCommand(fileId, "report.txt", "text/plain", 5, "Document", "Updated by AI"),
            Arg.Any<CancellationToken>());
        await mediator.Received(1).Send(new FinalizeRevisionUploadCommand(fileId, revisionId), Arg.Any<CancellationToken>());
        await mediator.DidNotReceive().Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveArtifact_Should_Stream_Docx_To_Storage_Finalize_And_Record_Bytes()
    {
        // Arrange
        const string docxMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        byte[] artifact = [0x50, 0x4B, 0x03, 0x04, 0x00, 0xFF, 0x10, 0x80];
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        Guid fileId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedUploadResponse(
                fileId,
                new Uri("https://files.test/upload/docx"),
                new Dictionary<string, string> { ["Content-Type"] = docxMime, ["x-artifact"] = "docx" },
                DateTimeOffset.UtcNow.AddMinutes(5)));
        mediator.Send(Arg.Any<FinalizeUploadCommand>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId,
                "User",
                null,
                "quarterly report.docx",
                docxMime,
                artifact.Length,
                Visibility.Private,
                FileAssetStatus.Available,
                0,
                DateTime.UtcNow,
                null));
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new()
        {
            Artifact = artifact,
            CommandStdout = artifact.Length.ToString(CultureInfo.InvariantCulture),
        };
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(
            db, Settings(), context, http: factory, mediator: mediator, users: users, currentUser: currentUser);
        ApprovalRequiredAIFunction function = tools.Create([AgentTools.SaveArtifactName])[3]
            .ShouldBeOfType<ApprovalRequiredAIFunction>();

        // Act
        string result = (await function.InvokeAsync(new AIFunctionArguments
        {
            ["path"] = "output/quarterly report.docx",
            ["fileName"] = "quarterly report.docx",
        }, CancellationToken.None))?.ToString() ?? string.Empty;

        // Assert
        result.ShouldStartWith("Saved 'quarterly report.docx'");
        result.ShouldContain(docxMime);
        result.ShouldContain(fileId.ToString());
        factory.LastDownloadPath.ShouldBe(
            "?path=%2Fhome%2Fuser%2Foutput%2Fquarterly%20report.docx&username=user");
        factory.LastPutUrl.ShouldBe("https://files.test/upload/docx");
        factory.LastPutBodyBytes.ShouldBe(artifact);
        factory.LastPutContentType.ShouldBe(docxMime);
        factory.LastPutHeaders["x-artifact"].ShouldBe("docx");
        await mediator.Received(1).Send(
            new RequestUploadUrlCommand(
                "User", userId, "quarterly report.docx", docxMime, artifact.Length,
                Visibility.Private, "Document"),
            Arg.Any<CancellationToken>());
        await mediator.Received(1).Send(new FinalizeUploadCommand(fileId), Arg.Any<CancellationToken>());
        AiSandboxInvocation invocation = (await db.AiSandboxInvocations.AsNoTracking().ToListAsync())
            .Single(x => x.Reason == "persist an artifact");
        invocation.ToolName.ShouldBe(AgentTools.SaveArtifactName);
        invocation.ArtifactBytes.ShouldBe(artifact.Length);
        invocation.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task SaveArtifact_Should_Create_A_New_Revision_When_Target_FileId_Is_Provided()
    {
        const string docxMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        byte[] artifact = [0x50, 0x4B, 0x03, 0x04, 0x00, 0xFF, 0x10, 0x80];
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        Guid fileId = Guid.CreateVersion7();
        Guid revisionId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<GetFileMetadataQuery>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId, "User", null, "source.docx", docxMime, artifact.Length, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null, CurrentVersionNumber: 1));
        mediator.Send(Arg.Any<RequestRevisionUploadUrlCommand>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedUploadResponse(
                fileId,
                new Uri("https://files.test/upload/revision"),
                new Dictionary<string, string> { ["Content-Type"] = docxMime },
                DateTimeOffset.UtcNow.AddMinutes(5),
                revisionId));
        mediator.Send(Arg.Any<FinalizeRevisionUploadCommand>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId, "User", null, "source.docx", docxMime, artifact.Length, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null,
                CurrentRevisionId: revisionId, CurrentVersionNumber: 2));
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new()
        {
            Artifact = artifact,
            CommandStdout = artifact.Length.ToString(CultureInfo.InvariantCulture),
        };
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(
            db, Settings(), context, http: factory, mediator: mediator, users: users, currentUser: currentUser);
        ApprovalRequiredAIFunction function = tools.Create([AgentTools.SaveArtifactName])[3]
            .ShouldBeOfType<ApprovalRequiredAIFunction>();

        string result = (await function.InvokeAsync(new AIFunctionArguments
        {
            ["path"] = "output/working.docx",
            ["fileName"] = "working.docx",
            ["fileId"] = fileId.ToString(),
        }, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldContain("source.docx");
        result.ShouldContain(fileId.ToString());
        result.ShouldContain("version 2");
        await mediator.Received(1).Send(
            new RequestRevisionUploadUrlCommand(fileId, "source.docx", docxMime, artifact.Length, "Document", "Updated by AI"),
            Arg.Any<CancellationToken>());
        await mediator.Received(1).Send(new FinalizeRevisionUploadCommand(fileId, revisionId), Arg.Any<CancellationToken>());
        await mediator.DidNotReceive().Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveArtifact_Should_Infer_The_Single_File_Read_In_The_Current_Run()
    {
        const string docxMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        byte[] artifact = [0x50, 0x4B, 0x03, 0x04, 0x00, 0xFF, 0x10, 0x80];
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        Guid fileId = Guid.CreateVersion7();
        Guid revisionId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<GetFileMetadataQuery>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId, "User", null, "source.docx", docxMime, artifact.Length, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null, CurrentVersionNumber: 1));
        mediator.Send(Arg.Any<GetFileDownloadUrlQuery>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedDownloadResponse(new Uri("https://files.test/source.docx"), DateTimeOffset.UtcNow.AddMinutes(5)));
        mediator.Send(Arg.Any<RequestRevisionUploadUrlCommand>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedUploadResponse(
                fileId,
                new Uri("https://files.test/upload/revision"),
                new Dictionary<string, string> { ["Content-Type"] = docxMime },
                DateTimeOffset.UtcNow.AddMinutes(5),
                revisionId));
        mediator.Send(Arg.Any<FinalizeRevisionUploadCommand>(), Arg.Any<CancellationToken>()).Returns(
            new FileAssetDto(
                fileId, "User", null, "source.docx", docxMime, artifact.Length, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null,
                CurrentRevisionId: revisionId, CurrentVersionNumber: 2));
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new()
        {
            Artifact = artifact,
            CommandStdout = artifact.Length.ToString(CultureInfo.InvariantCulture),
        };
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(
            db, Settings(), context, http: factory, mediator: mediator, users: users, currentUser: currentUser);
        IReadOnlyList<AITool> created = tools.Create([AgentTools.SaveArtifactName]);

        await ((AIFunction)created[0]).InvokeAsync(
            new AIFunctionArguments { ["fileId"] = fileId.ToString() }, CancellationToken.None);
        string result = (await ((AIFunction)created[3]).InvokeAsync(new AIFunctionArguments
        {
            ["path"] = "output/working.docx",
            ["fileName"] = "working.docx",
        }, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldContain(fileId.ToString());
        result.ShouldContain("version 2");
        await mediator.Received(1).Send(
            Arg.Any<RequestRevisionUploadUrlCommand>(), Arg.Any<CancellationToken>());
        await mediator.DidNotReceive().Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveArtifact_Should_Require_FileId_When_Multiple_Files_Were_Read()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        Guid firstId = Guid.CreateVersion7();
        Guid secondId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Is<GetFileMetadataQuery>(q => q.FileAssetId == firstId), Arg.Any<CancellationToken>())
            .Returns(new FileAssetDto(
                firstId, "User", null, "first.txt", "text/plain", 5, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null));
        mediator.Send(Arg.Is<GetFileMetadataQuery>(q => q.FileAssetId == secondId), Arg.Any<CancellationToken>())
            .Returns(new FileAssetDto(
                secondId, "User", null, "second.txt", "text/plain", 5, Visibility.Private,
                FileAssetStatus.Available, 0, DateTime.UtcNow, null));
        mediator.Send(Arg.Any<GetFileDownloadUrlQuery>(), Arg.Any<CancellationToken>()).Returns(
            new PresignedDownloadResponse(new Uri("https://files.test/source.txt"), DateTimeOffset.UtcNow.AddMinutes(5)));
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(
            db, Settings(), context, http: factory, mediator: mediator, users: users, currentUser: currentUser);
        IReadOnlyList<AITool> created = tools.Create([AgentTools.SaveArtifactName]);
        await ((AIFunction)created[0]).InvokeAsync(
            new AIFunctionArguments { ["fileId"] = firstId.ToString() }, CancellationToken.None);
        await ((AIFunction)created[0]).InvokeAsync(
            new AIFunctionArguments { ["fileId"] = secondId.ToString() }, CancellationToken.None);

        string result = (await ((AIFunction)created[3]).InvokeAsync(new AIFunctionArguments
        {
            ["path"] = "output/working.docx",
            ["fileName"] = "working.docx",
        }, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldContain("Multiple source files were read");
        await mediator.DidNotReceive().Send(Arg.Any<RequestRevisionUploadUrlCommand>(), Arg.Any<CancellationToken>());
        await mediator.DidNotReceive().Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("../secret.docx")]
    [InlineData("nested/../../secret.docx")]
    [InlineData("/etc/passwd.docx")]
    [InlineData(@"..\secret.docx")]
    public async Task SaveArtifact_Should_Reject_Path_Traversal_Before_Upload(string path)
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new();
        FakeLifecycle lifecycle = new();
        AgentTools tools = BuildTools(
            db, Settings(), http: factory, lifecycle: lifecycle, mediator: mediator,
            users: users, currentUser: currentUser);
        ApprovalRequiredAIFunction function = tools.Create([AgentTools.SaveArtifactName])[3]
            .ShouldBeOfType<ApprovalRequiredAIFunction>();

        // Act
        string result = (await function.InvokeAsync(new AIFunctionArguments
        {
            ["path"] = path,
            ["fileName"] = "secret.docx",
        }, CancellationToken.None))?.ToString() ?? string.Empty;

        // Assert
        result.ShouldBe("Save artifact failed: The artifact path must stay inside the sandbox workspace.");
        lifecycle.Started.ShouldBe(0);
        factory.Operations.ShouldBeEmpty();
        await mediator.DidNotReceive().Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>());
        await mediator.DidNotReceive().Send(Arg.Any<FinalizeUploadCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveArtifact_Should_Reject_When_Upload_Permission_Has_Been_Revoked()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
        IUserService users = Substitute.For<IUserService>();
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new();
        FakeLifecycle lifecycle = new();
        AgentTools tools = BuildTools(
            db, Settings(), http: factory, lifecycle: lifecycle, mediator: mediator,
            users: users, currentUser: currentUser);
        ApprovalRequiredAIFunction function = tools.Create([AgentTools.SaveArtifactName])[3]
            .ShouldBeOfType<ApprovalRequiredAIFunction>();
        AIFunctionArguments arguments = new() { ["path"] = "report.docx", ["fileName"] = "report.docx" };
        using CancellationTokenSource cancellation = new();

        // Act
        string result = (await function.InvokeAsync(arguments, cancellation.Token))?.ToString() ?? string.Empty;

        // Assert
        result.ShouldBe("You no longer have permission to upload files.");
        await users.Received(1).HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, cancellation.Token);
        lifecycle.Started.ShouldBe(0);
        factory.Operations.ShouldBeEmpty();
        await mediator.DidNotReceive().Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveArtifact_Should_Return_The_Mediator_Error_When_Upload_Authorization_Fails()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid userId = Guid.CreateVersion7();
        var mediator = Substitute.For<IMediator>();
#pragma warning disable CA2012 // NSubstitute stores this configured ValueTask; only the SUT consumes it.
        mediator.Send(Arg.Any<RequestUploadUrlCommand>(), Arg.Any<CancellationToken>()).Returns(
            new ValueTask<PresignedUploadResponse>(Task.FromException<PresignedUploadResponse>(
                new InvalidOperationException("storage quota exceeded"))));
#pragma warning restore CA2012
        IUserService users = Substitute.For<IUserService>();
        users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, Arg.Any<CancellationToken>()).Returns(true);
        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        CapturingFactory factory = new();
        AgentTools tools = BuildTools(
            db, Settings(), http: factory, mediator: mediator, users: users, currentUser: currentUser);
        ApprovalRequiredAIFunction function = tools.Create([AgentTools.SaveArtifactName])[3]
            .ShouldBeOfType<ApprovalRequiredAIFunction>();

        // Act
        string result = (await function.InvokeAsync(new AIFunctionArguments
        {
            ["path"] = "report.docx",
            ["fileName"] = "report.docx",
        }, CancellationToken.None))?.ToString() ?? string.Empty;

        // Assert
        result.ShouldBe("Save artifact failed: storage quota exceeded");
        factory.Operations.ShouldBe(["execute"]);
        factory.LastPutUrl.ShouldBeNull();
        await mediator.DidNotReceive().Send(Arg.Any<FinalizeUploadCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunSkillScriptAsync_Should_Upload_The_Script_And_Execute_The_Launcher_With_Json_Arguments()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        CapturingFactory factory = new() { CommandStdout = """{"ok":true}""" };
        AgentTools tools = BuildTools(db, Settings(), http: factory);
        using AgentFileSkillsSource source = CreateDocumentSkillSource(tools);
        (AgentFileSkill skill, AgentFileSkillScript script) = await DiscoverDocumentSkillAsync(
            source, CancellationToken.None);
        using JsonDocument document = JsonDocument.Parse("""["source.docx","working.docx","{\"operations\":[]}"]""");
        JsonElement? arguments = document.RootElement.Clone();

        // Act
        object? result = await script.RunAsync(skill, arguments, null, CancellationToken.None);

        // Assert
        result.ShouldNotBeNull();
        factory.Operations.ShouldBe(["upload", "execute"]);
        factory.LastUploadPath.ShouldBe(
            "?path=%2Fhome%2Fuser%2F.extensions%2Fword-edit%2Fedit_word.py&username=user");
        string uploadedScript = factory.LastUploadBody.ShouldNotBeNull();
        uploadedScript.ShouldContain(await File.ReadAllTextAsync(script.FullPath, CancellationToken.None));
        string command = factory.LastCommand.ShouldNotBeNull();
        command.ShouldContain("timeout --signal=TERM --kill-after=5s 120s");
        string inner = UnwrapCommand(command);
        inner.ShouldContain("base64 -d");
        inner.ShouldContain("cd '/home/user'");
        inner.ShouldContain("/home/user/.extensions/run_skill_script.py");
        Match invocation = Regex.Match(
            inner, @"python3 '[^']*run_skill_script\.py' '([^']+)' '([^']+)'$");
        invocation.Success.ShouldBeTrue();
        using JsonDocument decoded = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(invocation.Groups[1].Value)));
        decoded.RootElement.EnumerateArray().Select(x => x.GetString()).ShouldBe([
            "source.docx", "working.docx", """{"operations":[]}""",
        ]);
        invocation.Groups[2].Value.ShouldBe("/home/user/.extensions/word-edit/edit_word.py");
        AiSandboxInvocation metered = (await db.AiSandboxInvocations.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        metered.ToolName.ShouldBe(AgentTools.RunSkillScriptToolName);
        metered.Reason.ShouldBe("run word-edit/edit_word");
        metered.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task SkillScriptLauncher_Should_Execute_The_Requested_Script_With_The_Original_Arguments()
    {
        string root = Path.Combine(Path.GetTempPath(), $"fsh-skill-launcher-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(root);
        try
        {
            string scriptPath = Path.Combine(root, "edit_word.py");
            string launcherPath = Path.Combine(root, "run_skill_script.py");
            await File.WriteAllTextAsync(scriptPath, "import json, sys; print(json.dumps(sys.argv))", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(launcherPath, AgentTools.SkillScriptLauncher, TestContext.Current.CancellationToken);
            string encodedArguments = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                "[\"source.docx\",\"working.docx\",\"operations.json\"]"));
            ProcessStartInfo startInfo = new(OperatingSystem.IsWindows() ? "python" : "python3")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(launcherPath);
            startInfo.ArgumentList.Add(encodedArguments);
            startInfo.ArgumentList.Add(scriptPath);

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Python could not be started.");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);

            process.ExitCode.ShouldBe(0, await stderr);
            using JsonDocument document = JsonDocument.Parse(await stdout);
            document.RootElement.EnumerateArray().Select(x => x.GetString()).ShouldBe([
                scriptPath, "source.docx", "working.docx", "operations.json",
            ]);
        }
        catch (Win32Exception)
        {
            Assert.Skip("Python is required to execute the skill script launcher regression test.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"path":"source.docx"}""", "Skill script arguments must be a JSON array of strings.")]
    [InlineData("""["source.docx",42]""", "Skill script arguments must contain only strings.")]
    public async Task RunSkillScriptAsync_Should_Reject_Invalid_Arguments_Before_Opening_A_Sandbox(
        string json, string expectedMessage)
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        CapturingFactory factory = new();
        FakeLifecycle lifecycle = new();
        AgentTools tools = BuildTools(db, Settings(), http: factory, lifecycle: lifecycle);
        using AgentFileSkillsSource source = CreateDocumentSkillSource(tools);
        (AgentFileSkill skill, AgentFileSkillScript script) = await DiscoverDocumentSkillAsync(
            source, CancellationToken.None);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement? arguments = document.RootElement.Clone();

        // Act
        ArgumentException exception = await Should.ThrowAsync<ArgumentException>(async () =>
            await script.RunAsync(skill, arguments, null, CancellationToken.None));

        // Assert
        exception.Message.ShouldBe(expectedMessage);
        lifecycle.Started.ShouldBe(0);
        factory.Operations.ShouldBeEmpty();
        (await db.AiSandboxInvocations.CountAsync()).ShouldBe(0);
    }

    private static string UnwrapCommand(string command)
    {
        Match wrapped = Regex.Match(command,
            @"^timeout --signal=TERM --kill-after=5s \d+s /bin/bash -lc ""\$\(printf '%s' '([^']+)' \| base64 -d\)""$");
        wrapped.Success.ShouldBeTrue();
        return Encoding.UTF8.GetString(Convert.FromBase64String(wrapped.Groups[1].Value));
    }

    private static AgentFileSkillsSource CreateDocumentSkillSource(AgentTools tools)
    {
        AiExtensionCatalog catalog = new(
            Options.Create(new AiOptions()), NullLogger<AiExtensionCatalog>.Instance);
        AiExtensionDefinition extension = catalog.Get("word").ShouldNotBeNull();
        return new AgentFileSkillsSource(
            Path.Combine(extension.RootPath, "skills"),
            tools.RunSkillScriptAsync,
            new AgentFileSkillsSourceOptions { AllowedScriptExtensions = [".py"] });
    }

    private static async Task<(AgentFileSkill Skill, AgentFileSkillScript Script)> DiscoverDocumentSkillAsync(
        AgentFileSkillsSource source, CancellationToken cancellationToken)
    {
        AgentSkill discovered = (await source.GetSkillsAsync(
            new AgentSkillsSourceContext(Substitute.For<AIAgent>(), null!), cancellationToken)).ShouldHaveSingleItem();
        AgentFileSkill skill = discovered.ShouldBeOfType<AgentFileSkill>();
        skill.Frontmatter.Name.ShouldBe("word-edit");
        string content = await skill.GetContentAsync(cancellationToken);
        Match scriptEntry = Regex.Match(content, "<script name=\"([^\"]*edit_word[^\"]*)\"");
        scriptEntry.Success.ShouldBeTrue();
        AgentSkillScript? discoveredScript = await skill.GetScriptAsync(
            scriptEntry.Groups[1].Value, cancellationToken);
        return (skill, discoveredScript.ShouldNotBeNull().ShouldBeOfType<AgentFileSkillScript>());
    }

    private static AiOptions Settings(int commandTimeoutSeconds = 120) => new()
    {
        Sandbox = new AiSandboxOptions
        {
            Backend = AiSandboxOptions.AgsxBackend,
            Domain = "sandbox.test",
            ApiKey = "sbx-test",
            Template = "base",
            CommandTimeoutSeconds = commandTimeoutSeconds,
            SandboxTimeoutSeconds = 300,
            IdleGraceSeconds = 60,
        },
    };

    private static AgentTools BuildTools(
        AiDbContext db, AiOptions options, AiAgentSessionContext? context = null,
        IHttpClientFactory? http = null, bool unreachable = false, FakeLifecycle? lifecycle = null,
        IMediator? mediator = null, IUserService? users = null, ICurrentUser? currentUser = null)
    {
        IHttpClientFactory factory = http
            ?? (unreachable ? new UnansweredFactory() : new StubFactory());
        AiSandboxClient client = new(Options.Create(options), factory);
        AiSandboxLeaseStore leases = new(
            db,
            lifecycle ?? new FakeLifecycle(),
            new AiSecretProtector(new EphemeralDataProtectionProvider()),
            Options.Create(options),
            NullLogger<AiSandboxLeaseStore>.Instance);

        return new AgentTools(
            leases,
            context ?? new AiAgentSessionContext { ConversationId = Guid.CreateVersion7() },
            client,
            factory,
            mediator ?? Substitute.For<IMediator>(),
            users ?? Substitute.For<IUserService>(),
            currentUser ?? Substitute.For<ICurrentUser>(),
            Options.Create(options),
            NullLogger<AgentTools>.Instance);
    }

    /// <summary>Hands out a valid sandbox so the tools can be tested without a vendor.</summary>
    private sealed class StubFactory : IHttpClientFactory
    {
        public int Creates { get; private set; }

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) => new(new StubHandler(this), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class StubHandler(StubFactory owner) : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                // Only the control-plane create counts; the execution hop posts too.
                if (request.Method == System.Net.Http.HttpMethod.Post
                    && request.RequestUri!.AbsolutePath == "/sandboxes")
                {
                    owner.Creates++;
                }

                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new System.Net.Http.StringContent(
                        """
                        {"sandboxID":"sbx-stub-1","domain":"sandbox.test","envdAccessToken":"sit-1","envdVersion":"0.2.10","alias":"base"}
                        """,
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }
        }
    }

    private sealed class CapturingFactory : IHttpClientFactory
    {
        public byte[] Artifact { get; init; } = Encoding.UTF8.GetBytes("hello");
        public string CommandStdout { get; init; } = "5";
        public List<string> Operations { get; } = [];
        public string? LastCommand { get; private set; }
        public string? LastUploadPath { get; private set; }
        public string? LastUploadBody { get; private set; }
        public string? LastDownloadUrl { get; private set; }
        public string? LastDownloadPath { get; private set; }
        public string? LastPutUrl { get; private set; }
        public byte[]? LastPutBodyBytes { get; private set; }
        public string? LastPutBody { get; private set; }
        public string? LastPutContentType { get; private set; }
        public Dictionary<string, string> LastPutHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) => new(new Handler(this), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class Handler(CapturingFactory owner) : System.Net.Http.HttpMessageHandler
        {
            protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.Method == System.Net.Http.HttpMethod.Get
                    && request.RequestUri!.Host == "files.test")
                {
                    owner.LastDownloadUrl = request.RequestUri.AbsoluteUri;
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.ByteArrayContent(Encoding.UTF8.GetBytes("docx-content")),
                    };
                }

                if (request.Method == System.Net.Http.HttpMethod.Post
                    && request.RequestUri!.AbsolutePath == "/files")
                {
                    owner.Operations.Add("upload");
                    owner.LastUploadPath = request.RequestUri.Query;
                    owner.LastUploadBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.StringContent("[]", Encoding.UTF8, "application/json"),
                    };
                }

                if (request.Method == System.Net.Http.HttpMethod.Get
                    && request.RequestUri!.AbsolutePath == "/files")
                {
                    owner.Operations.Add("download");
                    owner.LastDownloadPath = request.RequestUri.Query;
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.ByteArrayContent(owner.Artifact),
                    };
                }

                if (request.Method == System.Net.Http.HttpMethod.Put
                    && request.RequestUri!.Host == "files.test")
                {
                    owner.Operations.Add("put");
                    owner.LastPutUrl = request.RequestUri.AbsoluteUri;
                    owner.LastPutBodyBytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                    owner.LastPutBody = Encoding.UTF8.GetString(owner.LastPutBodyBytes);
                    owner.LastPutContentType = request.Content.Headers.ContentType?.MediaType;
                    foreach ((string key, IEnumerable<string> values) in request.Content.Headers)
                    {
                        owner.LastPutHeaders[key] = string.Join(",", values);
                    }

                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK);
                }

                if (request.RequestUri!.AbsolutePath.Contains("/process.Process/Start", StringComparison.Ordinal))
                {
                    owner.Operations.Add("execute");
                    byte[] framed = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                    string payload = Encoding.UTF8.GetString(framed, 5, framed.Length - 5);
                    using JsonDocument document = JsonDocument.Parse(payload);
                    owner.LastCommand = document.RootElement.GetProperty("process")
                        .GetProperty("args")[2].GetString();
                    string stdout = JsonSerializer.Serialize(new
                    {
                        @event = new
                        {
                            data = new { stdout = Convert.ToBase64String(Encoding.UTF8.GetBytes(owner.CommandStdout)) },
                            end = new { exited = true, status = "exit status 0" },
                        },
                    });
                    byte[] result = Frame(stdout);
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.ByteArrayContent(result),
                    };
                }

                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new System.Net.Http.StringContent(
                        """
                        {"sandboxID":"sbx-stub-1","domain":"sandbox.test","envdAccessToken":"sit-1","envdVersion":"0.2.10","alias":"base"}
                        """,
                        Encoding.UTF8,
                        "application/json"),
                };
            }

            private static byte[] Frame(string json)
            {
                byte[] payload = Encoding.UTF8.GetBytes(json);
                byte[] framed = new byte[5 + payload.Length];
                BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(1, 4), (uint)payload.Length);
                payload.CopyTo(framed, 5);
                return framed;
            }
        }
    }

    /// <summary>Never answers, so the tools must degrade rather than tear the turn down.</summary>
    private sealed class UnansweredFactory : IHttpClientFactory
    {
#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) =>
            new(new UnansweredHandler(), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class UnansweredHandler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
                throw new System.Net.Http.HttpRequestException("no route to host");
        }
    }

    /// <summary>Control plane answers; the execution hop never produces a byte — the timeout path.</summary>
    private sealed class HangingExecutionFactory : IHttpClientFactory
    {
#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) => new(new Handler(), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class Handler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri!.AbsolutePath.Contains("/process.Process/Start", StringComparison.Ordinal))
                {
                    return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.StreamContent(new HangingStream()),
                    });
                }

                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new System.Net.Http.StringContent(
                        """
                        {"sandboxID":"sbx-stub-1","domain":"sandbox.test","envdAccessToken":"sit-1","envdVersion":"0.2.10","alias":"base"}
                        """,
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }
        }
    }

    private sealed class FakeLifecycle : IAiSandboxLifecycle
    {
        public int Started { get; private set; }

        public Task<AiSandboxHandle> StartAsync(
            string templateName, TimeSpan lifetime, string clientToken, CancellationToken cancellationToken = default)
        {
            Started++;
            return Task.FromResult(new AiSandboxHandle($"sbx-{Started}", "sandbox.test", DateTimeOffset.UtcNow.Add(lifetime), "sit-1", "0.2.10"));
        }

        public Task RenewAsync(
            string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiSandboxQuota(null, null, null, null));

        public int Suspended { get; private set; }

        public int Resumed { get; private set; }

        public Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Suspended++;
            return Task.CompletedTask;
        }

        public Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Resumed++;
            return Task.CompletedTask;
        }
    }
}