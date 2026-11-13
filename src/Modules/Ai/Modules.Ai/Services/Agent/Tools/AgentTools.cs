using System.Globalization;
using System.Text;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Sandboxes;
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
/// The agent's file and script tools. Every byte stays in the sandbox: reads and writes happen as
/// commands there, and only text crosses back into this process. Files enter through a short-lived
/// presigned GET and artifacts leave through a presigned PUT — the sandbox never holds cloud credentials.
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
    IMediator mediator,
    IUserService users,
    FSH.Framework.Core.Context.ICurrentUser currentUser,
    IOptions<AiOptions> options,
    ILogger<AgentTools> logger)
{
    public const string ReadFileName = "read_file";
    public const string ExecuteScriptName = "execute_script";
    public const string WriteFileName = "write_file";

    /// <summary>Part of the agent fingerprint: changing the toolset must invalidate stored sessions.</summary>
    public const string ToolsetSignature = "sandbox-v1:read_file,execute_script,write_file(approval)";

    private string Workspace => options.Value.Sandbox.Workspace;
    private const int MaxReadBytes = 65536;
    private const long MaxArtifactBytes = 32 * 1024 * 1024;

    public IReadOnlyList<AITool> Create() =>
    [
        AIFunctionFactory.Create(
            (string fileId, CancellationToken ct) => ReadFileAsync(fileId, ct), ReadFileName,
            "Reads a file the user already has in the system. Pass the file id. Returns its text."),
        AIFunctionFactory.Create(
            (string script, string language, CancellationToken ct) => ExecuteScriptAsync(script, language, ct),
            ExecuteScriptName,
            "Runs a script in an isolated sandbox and returns its output. language is 'python' or 'bash'. "
            + "Output is capped at 64 KB per stream, and a command that exceeds the sandbox time limit is killed."),
        new ApprovalRequiredAIFunction(AIFunctionFactory.Create(
            (string path, string content, CancellationToken ct) => WriteFileAsync(path, content, ct),
            WriteFileName,
            "Writes a file into the user's files. Requires human approval. Returns the new file id.")),
    ];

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
        string command = string.Create(CultureInfo.InvariantCulture,
            $"mkdir -p {Workspace} && curl -fsSL -o '{target}' \"$(printf '%s' '{B64(download.Url.ToString())}' | base64 -d)\" "
            + $"&& head -c {MaxReadBytes} '{target}'");

        return await RunAsync(ReadFileName, "read a referenced file", command, cancellationToken).ConfigureAwait(false);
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
        string path, string content, CancellationToken cancellationToken)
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

        if (size > MaxArtifactBytes)
        {
            return $"The artifact is {size} bytes, over the {MaxArtifactBytes} byte limit.";
        }

        PresignedUploadResponse upload = await mediator.Send(
            new RequestUploadUrlCommand("User", userId, name, "text/plain", size, Visibility.Private, "ai"),
            cancellationToken).ConfigureAwait(false);

        string headers = string.Concat(upload.RequiredHeaders
            .Select(h => string.Create(CultureInfo.InvariantCulture, $"-H '{h.Key}: {h.Value.Replace("'", string.Empty, StringComparison.Ordinal)}' ")));
        string put = string.Create(CultureInfo.InvariantCulture,
            $"curl -fsS -X PUT -T '{target}' {headers}\"$(printf '%s' '{B64(upload.UploadUrl.ToString())}' | base64 -d)\"");

        string uploaded = await RunAsync(WriteFileName, "upload an artifact", put, cancellationToken).ConfigureAwait(false);
        if (uploaded.StartsWith("Command failed", StringComparison.Ordinal))
        {
            return uploaded;
        }

        FileAssetDto finalized = await mediator
            .Send(new FinalizeUploadCommand(upload.FileAssetId), cancellationToken).ConfigureAwait(false);

        return string.Create(CultureInfo.InvariantCulture,
            $"Saved '{name}' ({size} bytes) as file {finalized.Id}.");
    }

    /// <summary>
    /// Run one command in the conversation's leased sandbox and meter it. The sandbox outlives the
    /// call: the lease is renewed while the conversation stays in use and reaped once it goes idle,
    /// which is what makes a second turn fast instead of paying for a fresh sandbox every time.
    /// </summary>
    private async Task<string> RunAsync(
        string toolName, string reason, string command, CancellationToken cancellationToken)
    {
        Guid conversationId = sessionContext.ConversationId;
        if (conversationId == Guid.Empty)
        {
            return "No conversation is bound to this turn, so no sandbox can be opened.";
        }

        AiSandboxLease lease;
        AiSandbox? target;
        try
        {
            lease = await leases.AcquireAsync(conversationId, cancellationToken).ConfigureAwait(false);
            target = await leases.OpenAsync(lease.Id, cancellationToken).ConfigureAwait(false);
            if (target is null)
            {
                return "Sandbox unavailable: the lease has no live sandbox.";
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // A sandbox outage must degrade to something the model can report, not tear down the run:
            // the caller has already paid for the turn and the transcript should still record it.
            return $"Sandbox unavailable: {ex.Message}";
        }

        long startedAt = Environment.TickCount64;
        bool succeeded = false;
        try
        {
            AiCommandResult result = await sandboxClient
                .RunAsync(target, command, cancellationToken: cancellationToken).ConfigureAwait(false);
            succeeded = result.ExitCode == 0;
            string combined = Combine(result.Stdout, result.Stderr);

            // A failing script is a result the model should see and react to, not a failed turn.
            return succeeded ? combined : $"Command failed (exit {result.ExitCode}): {combined}";
        }
        catch (TimeoutException ex)
        {
            // A killed command is a result the model can react to (shorter script, batched work);
            // the sandbox itself is fine, so this is not an outage.
            return $"Command timed out: {ex.Message}";
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return $"Sandbox unavailable: {ex.Message}";
        }
        finally
        {
            // Metering lands even for a failure: the vendor billed for the run either way.
            await RecordAsync(
                lease.Id, conversationId, toolName, reason,
                TimeSpan.FromMilliseconds(Environment.TickCount64 - startedAt), succeeded,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RecordAsync(
        Guid leaseId,
        Guid conversationId,
        string toolName,
        string reason,
        TimeSpan elapsed,
        bool succeeded,
        CancellationToken cancellationToken)
    {
        try
        {
            await leases.NoteAsync(
                leaseId,
                AiSandboxInvocation.Record(
                    leaseId, conversationId, toolName, reason,
                    DateTime.UtcNow, (long)elapsed.TotalMilliseconds, 0, succeeded),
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

    private static string SafeName(string fileName)
    {
        string name = Path.GetFileName(fileName ?? string.Empty);
        StringBuilder safe = new();
        foreach (char c in name)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            {
                safe.Append(c);
            }
        }

        string result = safe.ToString().Trim('.');
        return result.Length == 0 ? "artifact.txt" : result;
    }
}