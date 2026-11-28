using System.Globalization;
using System.Text;
using System.Text.Json;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Sandboxes;
using Microsoft.Agents.AI;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FSH.Modules.Files.Contracts.Authorization;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using FSH.Modules.Identity.Contracts.Services;
using Mediator;
using Microsoft.Extensions.AI;

namespace FSH.Modules.Ai.Services.Agent.Tools;

/// <summary>
/// The agent's file and script tools. Commands run inside the sandbox and the model receives text;
/// the backend streams file bytes between project storage and the sandbox without persisting a
/// second copy. Files enter through a short-lived presigned GET and artifacts leave through a
/// presigned PUT — the sandbox never holds cloud credentials.
///
/// <c>read_file</c> and <c>execute_script</c> are approval-free: the sandbox is the control for running
/// code, and reads are re-authorized against Files on every call. <c>write_file</c> is wrapped because
/// it creates a durable artifact, and it re-checks the upload permission at execution time — approval
/// may have been granted hours earlier.
/// </summary>
internal sealed class AgentTools(
    AiSandboxLeaseStore leases,
    AiAgentSessionContext sessionContext,
    AiSandboxClient sandboxClient,
    IHttpClientFactory httpClientFactory,
    IMediator mediator,
    IUserService users,
    FSH.Framework.Core.Context.ICurrentUser currentUser,
    IOptions<AiOptions> options,
    ILogger<AgentTools> logger)
{
    public const string ReadFileName = "read_file";
    public const string ExecuteScriptName = "execute_script";
    public const string WriteFileName = "write_file";
    public const string SaveArtifactName = "save_artifact";
    public const string RunSkillScriptToolName = "run_skill_script";

    /// <summary>Part of the agent fingerprint: changing the toolset must invalidate stored sessions.</summary>
    public const string ToolsetSignature = "sandbox-v6:read_file,execute_script,write_file(text-only,versioned),save_artifact(binary,versioned)";

    private string Workspace => options.Value.Sandbox.Workspace;
    private const int MaxReadBytes = 65536;
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();
    private readonly HashSet<Guid> _readFileIds = [];

    public IReadOnlyList<AITool> Create(IReadOnlyList<string> enabledExtensionTools, bool autoApprove = false)
    {
        List<AITool> tools =
        [
            AIFunctionFactory.Create(
                (string fileId, CancellationToken ct) => ReadFileAsync(fileId, ct), ReadFileName,
                "Reads a file the user already has in the system. Pass the file id. DOCX files return extracted text. The result includes the source fileId for versioned saving."),
            AIFunctionFactory.Create(
                (string script, string language, CancellationToken ct) => ExecuteScriptAsync(script, language, ct),
                ExecuteScriptName,
                "Runs a script in an isolated sandbox and returns its output. language is 'python' or 'bash'. "
                + "Output is capped at 64 KB per stream, and a command that exceeds the sandbox time limit is killed."),
        ];

        AIFunction writeFile = AIFunctionFactory.Create(
            (string path, string content, string? fileId = null, CancellationToken ct = default) =>
                WriteFileAsync(path, content, fileId, ct),
            WriteFileName,
            "Creates or updates a plain-text artifact in the user's files. Use only for text content such as "
            + ".txt or .csv. Do not use for binary or structured documents such as .docx, .xlsx, .pptx, "
            + ".pdf, images, or archives, and do not pass text extracted from those files. Use execute_script "
            + "to create or edit them in the sandbox instead. Pass the source fileId to save changes as a new "
            + "version of that file; omit it to update the only file read in this run, or create a new file when none was read. "
            + "Approval follows the conversation mode.");
        tools.Add(autoApprove ? writeFile : new ApprovalRequiredAIFunction(writeFile));

        if (enabledExtensionTools.Contains(SaveArtifactName, StringComparer.Ordinal))
        {
            AIFunction saveArtifact = AIFunctionFactory.Create(
                (string path, string fileName, string? fileId = null, CancellationToken ct = default) =>
                    SaveArtifactAsync(path, fileName, fileId, ct),
                SaveArtifactName,
                "Exports an existing binary or structured file from the sandbox into the user's project files. "
                + "Use for DOCX, XLSX, PPTX, PDF, images and archives created by execute_script or a Skill. "
                + "The path must be inside the sandbox workspace. Pass the source fileId to save changes as a new "
                + "version of that file; omit it to update the only file read in this run, or create a new file when none was read. "
                + "Approval follows the conversation mode.");
            tools.Add(autoApprove ? saveArtifact : new ApprovalRequiredAIFunction(saveArtifact));
        }

        return tools;
    }

    private async Task<string> ReadFileAsync(string fileId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(fileId, out Guid id))
        {
            return "fileId must be a GUID.";
        }

        // Both queries re-authorize against Files with the caller's identity, so a permission revoked
        // after the conversation started is caught here rather than at proposal time.
        FileAssetDto metadata = await mediator
            .Send(new GetFileMetadataQuery(id), cancellationToken).ConfigureAwait(false);
        PresignedDownloadResponse download = await mediator
            .Send(new GetFileDownloadUrlQuery(id), cancellationToken).ConfigureAwait(false);

        string target = $"{Workspace}/{SafeName(metadata.OriginalFileName)}";
        if (metadata.SizeBytes > AiSandboxClient.MaxFileBytes)
        {
            return $"The file is {metadata.SizeBytes} bytes, over the {AiSandboxClient.MaxFileBytes} byte sandbox limit.";
        }

        string read;
        if (IsDocx(metadata))
        {
            read = ExtractDocxText(target);
        }
        else if (IsXlsx(metadata))
        {
            read = ExtractXlsxText(target);
        }
        else if (IsPptx(metadata))
        {
            read = ExtractPptxText(target);
        }
        else
        {
            read = $"head -c {MaxReadBytes} '{target}'";
        }
        string command = $"mkdir -p {Workspace} && {read}";

        ToolRunResult readResult = await RunOperationAsync(
            ReadFileName,
            "read a referenced file",
            async (sandbox, token) =>
            {
                await DownloadToSandboxAsync(sandbox, download, target, metadata.SizeBytes, token).ConfigureAwait(false);
                AiCommandResult result = await sandboxClient.RunAsync(sandbox, command, cancellationToken: token)
                    .ConfigureAwait(false);
                return FormatResult(result);
            },
            cancellationToken).ConfigureAwait(false);
        _readFileIds.Add(id);
        return $"Source fileId: {id}\n{readResult.Output}";
    }

    private async Task<string> ExecuteScriptAsync(
        string script, string language, CancellationToken cancellationToken)
    {
        string interpreter = (language?.Trim() ?? string.Empty).ToUpperInvariant() switch
        {
            "PYTHON" or "" => "python3",
            "BASH" or "SH" => "bash",
            _ => string.Empty,
        };

        if (interpreter.Length == 0)
        {
            return "language must be 'python' or 'bash'.";
        }

        string path = $"{Workspace}/.agent_script.{(interpreter == "bash" ? "sh" : "py")}";
        string command = string.Create(CultureInfo.InvariantCulture,
            $"mkdir -p {Workspace} && printf '%s' '{B64(script)}' | base64 -d > '{path}' "
            + $"&& cd {Workspace} && {interpreter} '{path}'");

        return await RunAsync(ExecuteScriptName, "run a script", command, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> WriteFileAsync(
        string path, string content, string? fileId, CancellationToken cancellationToken)
    {
        try
        {
            Guid userId = currentUser.GetUserId();
            if (!await users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, cancellationToken)
                .ConfigureAwait(false))
            {
                return "You no longer have permission to upload files.";
            }

            string name = SafeName(path);
            string target = $"{Workspace}/{name}";
            string write = string.Create(CultureInfo.InvariantCulture,
                $"mkdir -p {Workspace} && printf '%s' '{B64(content)}' | base64 -d > '{target}' && wc -c < '{target}'");

            string sized = await RunAsync(WriteFileName, "stage an artifact", write, cancellationToken).ConfigureAwait(false);
            if (!long.TryParse(sized.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long size))
            {
                return $"Could not determine the artifact size: {sized}";
            }

            if (size > AiSandboxClient.MaxFileBytes)
            {
                return $"The artifact is {size} bytes, over the {AiSandboxClient.MaxFileBytes} byte limit.";
            }

            FileAssetDto finalized = await PersistArtifactAsync(
                WriteFileName, "persist an artifact", target, name, "text/plain", "Document", size, fileId,
                cancellationToken).ConfigureAwait(false);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "Saved text artifact {FileId} version {Version} ({Size} bytes) for conversation {ConversationId}.",
                    finalized.Id, finalized.CurrentVersionNumber, size, sessionContext.ConversationId);
            }
            return string.Create(CultureInfo.InvariantCulture,
                $"Saved '{finalized.OriginalFileName}' ({size} bytes) as file {finalized.Id} (version {finalized.CurrentVersionNumber}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "write_file failed for conversation {ConversationId}.", sessionContext.ConversationId);
            return $"Write file failed: {ex.Message}";
        }
    }

    private async Task<string> SaveArtifactAsync(
        string path, string fileName, string? fileId, CancellationToken cancellationToken)
    {
        try
        {
            Guid userId = currentUser.GetUserId();
            if (!await users.HasPermissionAsync(userId.ToString(), FilesPermissions.Upload, cancellationToken)
                .ConfigureAwait(false))
            {
                return "You no longer have permission to upload files.";
            }

            string source = ResolveArtifactPath(path);
            string name = Path.GetFileName(fileName.Trim());
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Length > 260)
            {
                return "fileName must be a valid file name.";
            }

            string sized = await RunAsync(
                SaveArtifactName, "inspect artifact", $"wc -c < '{source}'", cancellationToken).ConfigureAwait(false);
            if (!long.TryParse(sized.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long size))
            {
                return $"Could not determine the artifact size: {sized}";
            }

            if (size > AiSandboxClient.MaxFileBytes)
            {
                return $"The artifact is {size} bytes, over the {AiSandboxClient.MaxFileBytes} byte limit.";
            }

            string contentType = ContentTypes.TryGetContentType(name, out string? mime)
                ? mime
                : "application/octet-stream";
            FileAssetDto finalized = await PersistArtifactAsync(
                SaveArtifactName, "persist an artifact", source, name, contentType, CategoryFor(name), size, fileId,
                cancellationToken).ConfigureAwait(false);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "Saved artifact {FileId} version {Version} ({Size} bytes, {ContentType}) for conversation {ConversationId}.",
                    finalized.Id, finalized.CurrentVersionNumber, size, contentType, sessionContext.ConversationId);
            }
            return string.Create(CultureInfo.InvariantCulture,
                $"Saved '{finalized.OriginalFileName}' ({size} bytes, {contentType}) as file {finalized.Id} (version {finalized.CurrentVersionNumber}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "save_artifact failed for conversation {ConversationId}.", sessionContext.ConversationId);
            return $"Save artifact failed: {ex.Message}";
        }
    }

    private async Task<FileAssetDto> PersistArtifactAsync(
        string toolName,
        string reason,
        string sourcePath,
        string fileName,
        string contentType,
        string category,
        long size,
        string? fileId,
        CancellationToken cancellationToken)
    {
        Guid userId = currentUser.GetUserId();
        Guid? targetFileId = ResolveTargetFileId(fileId);
        string name = fileName;
        if (targetFileId is { } id)
        {
            FileAssetDto metadata = await mediator
                .Send(new GetFileMetadataQuery(id), cancellationToken).ConfigureAwait(false);
            name = metadata.OriginalFileName;
            if (ContentTypes.TryGetContentType(name, out string? originalMime))
            {
                contentType = originalMime;
            }
        }

        PresignedUploadResponse upload = targetFileId is null
            ? await mediator.Send(
                new RequestUploadUrlCommand("User", userId, name, contentType, size, Visibility.Private, category),
                cancellationToken).ConfigureAwait(false)
            : await mediator.Send(
                new RequestRevisionUploadUrlCommand(targetFileId.Value, name, contentType, size, category, "Updated by AI"),
                cancellationToken).ConfigureAwait(false);

        ToolRunResult persisted = await RunOperationAsync(
            toolName,
            reason,
            async (sandbox, token) =>
            {
                await sandboxClient.DownloadFileAsync(
                    sandbox,
                    sourcePath,
                    (file, transferToken) => UploadToStorageAsync(upload, file, transferToken),
                    token).ConfigureAwait(false);
                return new ToolRunResult(true, string.Empty);
            },
            cancellationToken,
            size).ConfigureAwait(false);
        if (!persisted.Succeeded)
        {
            throw new InvalidOperationException(persisted.Output);
        }

        return targetFileId is null
            ? await mediator
                .Send(new FinalizeUploadCommand(upload.FileAssetId), cancellationToken).ConfigureAwait(false)
            : await mediator
                .Send(new FinalizeRevisionUploadCommand(upload.FileAssetId, upload.RevisionId), cancellationToken)
                .ConfigureAwait(false);
    }

    private Guid? ResolveTargetFileId(string? fileId)
    {
        if (!string.IsNullOrWhiteSpace(fileId))
        {
            return Guid.TryParse(fileId, out Guid id)
                ? id
                : throw new ArgumentException("fileId must be a GUID.");
        }

        return _readFileIds.Count switch
        {
            0 => null,
            1 => _readFileIds.Single(),
            _ => throw new InvalidOperationException(
                "Multiple source files were read in this run; pass the target fileId explicitly."),
        };
    }

    internal async Task<object?> RunSkillScriptAsync(
        AgentSkill skill,
        AgentFileSkillScript script,
        JsonElement? arguments,
        IServiceProvider? serviceProvider,
        CancellationToken cancellationToken)
    {
        if (arguments is not { ValueKind: JsonValueKind.Array })
        {
            throw new ArgumentException("Skill script arguments must be a JSON array of strings.");
        }

        List<string> values = [];
        foreach (JsonElement element in arguments.Value.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("Skill script arguments must contain only strings.");
            }

            string value = element.GetString() ?? string.Empty;
            if (value.Length > 32_768)
            {
                throw new ArgumentException("A skill script argument exceeds the 32 KB limit.");
            }

            values.Add(value);
        }

        if (values.Count > 32)
        {
            throw new ArgumentException("A skill script accepts at most 32 arguments.");
        }

        string skillName = SafeName(skill.Frontmatter.Name);
        string scriptName = SafeName(Path.GetFileNameWithoutExtension(script.Name));
        string scriptPath = $"{Workspace}/.extensions/{skillName}/{scriptName}.py";
        string launcherPath = $"{Workspace}/.extensions/run_skill_script.py";
        string command = string.Create(CultureInfo.InvariantCulture,
            $"mkdir -p '{Workspace}/.extensions/{skillName}' && printf '%s' '{B64(SkillScriptLauncher)}' "
            + $"| base64 -d > '{launcherPath}' && cd '{Workspace}' && python3 '{launcherPath}' "
            + $"'{B64(JsonSerializer.Serialize(values))}' '{scriptPath}'");

        return await RunOperationAsync(
            RunSkillScriptToolName,
            $"run {skillName}/{scriptName}",
            async (sandbox, token) =>
            {
                await using FileStream source = File.OpenRead(script.FullPath);
                if (source.Length > 1024 * 1024)
                {
                    throw new InvalidDataException("A skill script exceeds the 1 MB limit.");
                }

                await sandboxClient.UploadFileAsync(sandbox, scriptPath, source, source.Length, token)
                    .ConfigureAwait(false);
                return FormatResult(await sandboxClient.RunAsync(sandbox, command, cancellationToken: token)
                    .ConfigureAwait(false));
            },
            cancellationToken).ConfigureAwait(false);
    }

    private string ResolveArtifactPath(string path)
    {
        string candidate = path.Replace('\\', '/').Trim();
        string root = Workspace.TrimEnd('/');
        string full = candidate.StartsWith('/', StringComparison.Ordinal) ? candidate : $"{root}/{candidate}";
        string[] segments = full.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(x => x is "." or "..") || full.Contains('\'', StringComparison.Ordinal)
            || full.Contains('\r', StringComparison.Ordinal) || full.Contains('\n', StringComparison.Ordinal)
            || full.Contains('\0', StringComparison.Ordinal)
            || !full.StartsWith(root + "/", StringComparison.Ordinal))
        {
            throw new ArgumentException("The artifact path must stay inside the sandbox workspace.");
        }

        return full;
    }

    private static string CategoryFor(string fileName) => Path.GetExtension(fileName).ToUpperInvariant() switch
    {
        ".JPG" or ".JPEG" or ".PNG" or ".WEBP" or ".GIF" or ".ICO" => "Image",
        ".ZIP" => "Archive",
        _ => "Document",
    };

    /// <summary>
    /// Run one command in the conversation's leased sandbox and meter it. The sandbox outlives the
    /// call: the lease is renewed while the conversation stays in use and reaped once it goes idle,
    /// which is what makes a second turn fast instead of paying for a fresh sandbox every time.
    /// </summary>
    private async Task<string> RunAsync(
        string toolName, string reason, string command, CancellationToken cancellationToken)
    {
        ToolRunResult result = await RunOperationAsync(
            toolName,
            reason,
            async (sandbox, token) => FormatResult(await sandboxClient
                .RunAsync(sandbox, command, cancellationToken: token).ConfigureAwait(false)),
            cancellationToken).ConfigureAwait(false);
        return result.Output;
    }

    private async Task<ToolRunResult> RunOperationAsync(
        string toolName,
        string reason,
        Func<AiSandbox, CancellationToken, Task<ToolRunResult>> operation,
        CancellationToken cancellationToken,
        long artifactBytes = 0)
    {
        Guid conversationId = sessionContext.ConversationId;
        if (conversationId == Guid.Empty)
        {
            return new ToolRunResult(false, "No conversation is bound to this turn, so no sandbox can be opened.");
        }

        AiSandboxLease lease;
        AiSandbox? target;
        try
        {
            lease = await leases.AcquireAsync(conversationId, cancellationToken).ConfigureAwait(false);
            target = await leases.OpenAsync(lease.Id, cancellationToken).ConfigureAwait(false);
            if (target is null)
            {
                return new ToolRunResult(false, "Sandbox unavailable: the lease has no live sandbox.");
            }

            TimeSpan operationWindow = TimeSpan.FromSeconds(
                Math.Max(options.Value.Sandbox.CommandTimeoutSeconds, options.Value.Sandbox.FileTransferTimeoutSeconds) + 30);
            await leases.KeepAliveAsync(lease.Id, operationWindow, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // A sandbox outage must degrade to something the model can report, not tear down the run:
            // the caller has already paid for the turn and the transcript should still record it.
            return new ToolRunResult(false, $"Sandbox unavailable: {ex.Message}");
        }

        long startedAt = Environment.TickCount64;
        bool succeeded = false;
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "AI tool {ToolName} started for conversation {ConversationId}: {Reason}",
                toolName, conversationId, reason);
        }
        try
        {
            ToolRunResult result = await operation(target, cancellationToken).ConfigureAwait(false);
            succeeded = result.Succeeded;
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "AI tool {ToolName} finished for conversation {ConversationId}: {Succeeded}, {DurationMs} ms, {ArtifactBytes} bytes",
                    toolName, conversationId, succeeded, Environment.TickCount64 - startedAt, artifactBytes);
            }
            return result;
        }
        catch (TimeoutException ex)
        {
            // A killed command is a result the model can react to (shorter script, batched work);
            // the sandbox itself is fine, so this is not an outage.
            logger.LogWarning(ex, "AI tool {ToolName} timed out for conversation {ConversationId}.", toolName, conversationId);
            return new ToolRunResult(false, $"Command timed out: {ex.Message}");
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "AI tool {ToolName} failed for conversation {ConversationId}.", toolName, conversationId);
            return new ToolRunResult(false, $"Sandbox unavailable: {ex.Message}");
        }
        finally
        {
            // Metering lands even for a failure: the vendor billed for the run either way.
            await RecordAsync(
                lease.Id, conversationId, toolName, reason,
                TimeSpan.FromMilliseconds(Environment.TickCount64 - startedAt), succeeded,
                artifactBytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DownloadToSandboxAsync(
        AiSandbox sandbox,
        PresignedDownloadResponse download,
        string target,
        long expectedSize,
        CancellationToken cancellationToken)
    {
        await WithTransferTimeoutAsync(async token =>
        {
            using HttpClient http = httpClientFactory.CreateClient(AiSandboxClient.ExecutionHttpClientName);
            using HttpRequestMessage request = new(HttpMethod.Get, download.Url);
            using HttpResponseMessage response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                await ThrowStorageFailure(response, token).ConfigureAwait(false);
            }

            long? length = response.Content.Headers.ContentLength;
            if ((length ?? expectedSize) > AiSandboxClient.MaxFileBytes)
            {
                throw new InvalidDataException(
                    $"The file exceeds the {AiSandboxClient.MaxFileBytes} byte sandbox transfer limit.");
            }

            await using Stream content = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await sandboxClient.UploadFileAsync(sandbox, target, content, length, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task UploadToStorageAsync(
        PresignedUploadResponse upload,
        AiSandboxFileContent file,
        CancellationToken cancellationToken)
    {
        await WithTransferTimeoutAsync(async token =>
        {
            using HttpClient http = httpClientFactory.CreateClient(AiSandboxClient.ExecutionHttpClientName);
            using StreamContent content = new(file.Content);
            if (file.ContentLength is not null)
            {
                content.Headers.ContentLength = file.ContentLength;
            }

            using HttpRequestMessage request = new(HttpMethod.Put, upload.UploadUrl) { Content = content };
            foreach ((string key, string value) in upload.RequiredHeaders)
            {
                request.Content.Headers.TryAddWithoutValidation(key, value);
            }

            using HttpResponseMessage response = await http
                .SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                await ThrowStorageFailure(response, token).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task WithTransferTimeoutAsync(
        Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(TimeSpan.FromSeconds(options.Value.Sandbox.FileTransferTimeoutSeconds));
        try
        {
            await operation(bound.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The file transfer exceeded the {options.Value.Sandbox.FileTransferTimeoutSeconds}s limit.");
        }
    }

    private static async Task ThrowStorageFailure(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        throw new HttpRequestException(
            $"File storage answered {(int)response.StatusCode}: {body}",
            inner: null,
            statusCode: response.StatusCode);
    }

    private static ToolRunResult FormatResult(AiCommandResult result)
    {
        string combined = Combine(result.Stdout, result.Stderr);
        return result.ExitCode == 0
            ? new ToolRunResult(true, combined)
            : new ToolRunResult(false, $"Command failed (exit {result.ExitCode}): {combined}");
    }

    private sealed record ToolRunResult(bool Succeeded, string Output);

    private async Task RecordAsync(
        Guid leaseId,
        Guid conversationId,
        string toolName,
        string reason,
        TimeSpan elapsed,
        bool succeeded,
        long artifactBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            await leases.NoteAsync(
                leaseId,
                AiSandboxInvocation.Record(
                    leaseId, conversationId, toolName, reason,
                    DateTime.UtcNow, (long)elapsed.TotalMilliseconds, artifactBytes, succeeded),
                cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // Losing a metering row must never turn a finished turn into a failed one.
            logger.LogWarning(ex, "Failed to record a sandbox invocation for {ToolName}", toolName);
        }
    }

    private static string Combine(string? stdout, string? stderr)
    {
        string output = (stdout ?? string.Empty).TrimEnd();
        string errors = (stderr ?? string.Empty).TrimEnd();
        return errors.Length == 0 ? output : $"{output}\n[stderr]\n{errors}";
    }

    // Everything the model supplies reaches the shell as base64, so no quoting or metacharacter in it
    // can change the command. Only the file name is interpolated, and it is reduced to a safe basename.
    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static bool IsDocx(FileAssetDto metadata) =>
        metadata.OriginalFileName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
        || metadata.ContentType.Contains("wordprocessingml", StringComparison.OrdinalIgnoreCase);

    private static bool IsXlsx(FileAssetDto metadata) =>
        metadata.OriginalFileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
        || metadata.ContentType.Contains("spreadsheetml", StringComparison.OrdinalIgnoreCase);

    private static bool IsPptx(FileAssetDto metadata) =>
        metadata.OriginalFileName.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase)
        || metadata.ContentType.Contains("presentationml", StringComparison.OrdinalIgnoreCase);

    private string ExtractDocxText(string target)
    {
        string scriptPath = $"{Workspace}/.agent_read_docx.py";
        return string.Create(CultureInfo.InvariantCulture,
            $"printf '%s' '{B64(DocxTextScript)}' | base64 -d > '{scriptPath}' && python3 '{scriptPath}' '{target}'");
    }

    private string ExtractXlsxText(string target)
    {
        string scriptPath = $"{Workspace}/.agent_read_xlsx.py";
        return string.Create(CultureInfo.InvariantCulture,
            $"printf '%s' '{B64(XlsxTextScript)}' | base64 -d > '{scriptPath}' && python3 '{scriptPath}' '{target}'");
    }

    private string ExtractPptxText(string target)
    {
        string scriptPath = $"{Workspace}/.agent_read_pptx.py";
        return string.Create(CultureInfo.InvariantCulture,
            $"printf '%s' '{B64(PptxTextScript)}' | base64 -d > '{scriptPath}' && python3 '{scriptPath}' '{target}'");
    }

    private static string SafeName(string fileName)
    {
        string name = Path.GetFileName(fileName ?? string.Empty);
        string stem = Path.GetFileNameWithoutExtension(name);
        StringBuilder safe = new();
        foreach (char c in stem)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            {
                safe.Append(c);
            }
        }

        string result = safe.ToString().Trim('.');
        if (result.Length == 0)
        {
            result = "file";
        }

        string extension = Path.GetExtension(name);
        if (extension.Length > 1)
        {
            StringBuilder safeExtension = new();
            foreach (char c in extension)
            {
                if (char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
                {
                    safeExtension.Append(c);
                }
            }

            string suffix = safeExtension.ToString().Trim('.');
            if (suffix.Length > 0)
            {
                result += "." + suffix;
            }
        }

        return result;
    }

    internal const string SkillScriptLauncher =
        """
        import base64
        import json
        import runpy
        import sys

        script_path = sys.argv[2]
        arguments = json.loads(base64.b64decode(sys.argv[1]))
        sys.argv = [script_path, *arguments]
        runpy.run_path(script_path, run_name="__main__")
        """;

    private const string DocxTextScript =
        """
        import sys
        import zipfile
        import xml.etree.ElementTree as ET

        path = sys.argv[1]
        namespace = {"w": "http://schemas.openxmlformats.org/wordprocessingml/2006/main"}
        with zipfile.ZipFile(path) as archive:
            document = archive.getinfo("word/document.xml")
            if document.file_size > 8 * 1024 * 1024:
                raise ValueError("DOCX document.xml exceeds the 8 MB extraction limit.")
            raw = archive.read(document)
        upper = raw.upper()
        if b"<!DOCTYPE" in upper or b"<!ENTITY" in upper:
            raise ValueError("DOCX XML declarations with DTD or entities are not accepted.")
        root = ET.fromstring(raw)
        paragraphs = []
        for paragraph in root.findall(".//w:p", namespace):
            text = "".join(node.text or "" for node in paragraph.findall(".//w:t", namespace))
            if text.strip():
                paragraphs.append(text)
        sys.stdout.write("\n".join(paragraphs)[:65536])
        """;

    private const string XlsxTextScript =
        """
        import sys
        import zipfile
        from openpyxl import load_workbook

        path = sys.argv[1]
        if not zipfile.is_zipfile(path):
            raise ValueError("XLSX is not a valid ZIP package.")
        with zipfile.ZipFile(path) as archive:
            if "xl/workbook.xml" not in archive.namelist():
                raise ValueError("XLSX is missing xl/workbook.xml.")
        workbook = load_workbook(path, read_only=True, data_only=False, keep_links=False)
        lines = []
        for sheet in workbook.worksheets[:20]:
            lines.append(f"[Sheet {sheet.title}]")
            for row in sheet.iter_rows(min_row=1, max_row=200, max_col=50, values_only=True):
                values = ["" if value is None else str(value) for value in row]
                if any(values):
                    lines.append("\t".join(values).rstrip())
        workbook.close()
        sys.stdout.write("\n".join(lines)[:65536])
        """;

    private const string PptxTextScript =
        """
        import sys
        import zipfile
        from pptx import Presentation

        path = sys.argv[1]
        if not zipfile.is_zipfile(path):
            raise ValueError("PPTX is not a valid ZIP package.")
        with zipfile.ZipFile(path) as archive:
            if "ppt/presentation.xml" not in archive.namelist():
                raise ValueError("PPTX is missing ppt/presentation.xml.")
        presentation = Presentation(path)
        lines = []
        for number, slide in enumerate(presentation.slides[:100], start=1):
            lines.append(f"[Slide {number}]")
            for shape in slide.shapes:
                if getattr(shape, "has_text_frame", False) and shape.text.strip():
                    lines.append(shape.text.strip())
        sys.stdout.write("\n".join(lines)[:65536])
        """;
}