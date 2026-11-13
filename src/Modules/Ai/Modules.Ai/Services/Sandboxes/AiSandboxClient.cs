using System.Buffers.Binary;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Sandboxes;

/// <summary>
/// The sandbox transport, written against the vendor's own wire rather than a generated SDK.
///
/// Two hops, and they differ in kind:
/// <list type="bullet">
/// <item><b>Control plane</b> — <c>https://api.{Domain}</c>, plain REST, bearer key. Create / renew / release.</item>
/// <item><b>Execution</b> — <c>https://49983-{sandboxId}.{Domain}</c>, connect-RPC framed envelopes.</item>
/// </list>
///
/// Why not a vendor SDK: the community C# one is generated from the E2B control-plane spec and
/// hand-ports the execution half, where the drift is. AGSX's end-of-command event is
/// <c>{"exited":true,"status":"exit status 0"}</c> where that SDK demands <c>exitCode</c>, so every
/// command died at the last frame. The framing below is taken from captured traffic, not from
/// protocol memory.
/// </summary>
public sealed class AiSandboxClient(IOptions<AiOptions> options, IHttpClientFactory httpClientFactory)
{
    public const string HttpClientName = "AiSandbox";

    /// <summary>
    /// The execution hop gets its own client, and it gets no resilience pipeline: a retried command
    /// is a script that ran twice, and the standard attempt/total timeouts (10s/30s by default) are
    /// shorter than a legitimate command. <see cref="RunAsync"/> bounds it with
    /// <see cref="AiSandboxOptions.CommandTimeoutSeconds"/> instead.
    /// </summary>
    public const string ExecutionHttpClientName = "AiSandboxExecution";

    // envd is addressed as a port-prefixed subdomain of the sandbox root domain, never as a path.
    private const int EnvdPort = 49983;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private AiSandboxOptions Settings => options.Value.Sandbox;

    public bool IsConfigured => Settings.IsConfigured;

    public async Task<AiSandbox> CreateAsync(CancellationToken cancellationToken = default)
    {
        AiSandboxOptions settings = RequireConfigured();
        using JsonDocument response = await SendAsync(
            HttpMethod.Post,
            "/sandboxes",
            new { templateId = settings.Template!.Trim(), timeout = settings.SandboxTimeoutSeconds },
            settings,
            cancellationToken).ConfigureAwait(false);

        return ReadSandbox(response.RootElement);
    }

    /// <summary>Extend a sandbox's life. The vendor's own ceiling still applies.</summary>
    public async Task RenewAsync(
        string sandboxId, TimeSpan? lifetime = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);

        AiSandboxOptions settings = RequireConfigured();
        int seconds = (int)(lifetime ?? TimeSpan.FromSeconds(settings.SandboxTimeoutSeconds)).TotalSeconds;

        using JsonDocument _ = await SendAsync(
            HttpMethod.Post,
            $"/sandboxes/{sandboxId}/timeout",
            new { timeout = seconds },
            settings,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Release a sandbox. Releasing something already gone is not an error.</summary>
    public async Task KillAsync(string sandboxId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);

        AiSandboxOptions settings = RequireConfigured();
        using HttpClient http = httpClientFactory.CreateClient(HttpClientName);
        using HttpRequestMessage request = new(HttpMethod.Delete, new Uri(settings.ControlPlaneBase + $"/sandboxes/{sandboxId}"));
        Authorise(request, settings);

        using HttpResponseMessage response = await http
            .SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is not (System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.OK)
            && response.StatusCode is not System.Net.HttpStatusCode.NotFound)
        {
            await ThrowFailure(response, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Run a shell command in the sandbox and collect its output. Only text crosses back into this
    /// process; file bytes never do. The command is killed after <paramref name="timeout"/>, or
    /// <see cref="AiSandboxOptions.CommandTimeoutSeconds"/> when it is not supplied; a caller
    /// cancellation is never mistaken for that timeout.
    /// </summary>
    public async Task<AiCommandResult> RunAsync(
        AiSandbox sandbox,
        string command,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        AiSandboxOptions settings = RequireConfigured();
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(settings.CommandTimeoutSeconds);
        using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(limit);

        try
        {
            using HttpClient http = httpClientFactory.CreateClient(ExecutionHttpClientName);
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri(EnvdUri(settings, sandbox), "/process.Process/Start"))
            {
                Content = new ByteArrayContent(StartEnvelope(command)),
                Version = System.Net.HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/connect+json");
            AddEnvdHeaders(request, settings, sandbox);

            using HttpResponseMessage response = await http
                .SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, bound.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                await ThrowFailure(response, bound.Token).ConfigureAwait(false);
            }

            await using Stream body = await response.Content.ReadAsStreamAsync(bound.Token).ConfigureAwait(false);
            return await ReadResultAsync(body, bound.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The command exceeded the {(int)limit.TotalSeconds}s limit.");
        }
    }

    // ── control plane ────────────────────────────────────────────────────────

    private async Task<JsonDocument> SendAsync(
        HttpMethod method, string path, object payload, AiSandboxOptions settings, CancellationToken cancellationToken)
    {
        using HttpClient http = httpClientFactory.CreateClient(HttpClientName);
        using HttpRequestMessage request = new(method, new Uri(settings.ControlPlaneBase + path))
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json"),
        };
        Authorise(request, settings);

        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await ThrowFailure(response, cancellationToken).ConfigureAwait(false);
        }

        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(text);
    }

    private static void Authorise(HttpRequestMessage request, AiSandboxOptions settings) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey!.Trim());

    /// <summary>
    /// Field names are the vendor's: <c>sandboxID</c> is capitalised and <c>envdAccessToken</c> is
    /// what the execution hop authenticates with. Anything else in the payload is ignored.
    /// </summary>
    private static AiSandbox ReadSandbox(JsonElement element) => new(
        element.GetProperty("sandboxID").GetString() ?? string.Empty,
        element.TryGetProperty("domain", out JsonElement domain) ? domain.GetString() : null,
        element.TryGetProperty("envdAccessToken", out JsonElement token) ? token.GetString() : null,
        element.TryGetProperty("envdVersion", out JsonElement version) ? version.GetString() ?? string.Empty : string.Empty,
        element.TryGetProperty("alias", out JsonElement alias) ? alias.GetString() : null);

    // ── execution (connect-RPC) ──────────────────────────────────────────────

    private static Uri EnvdUri(AiSandboxOptions settings, AiSandbox sandbox)
    {
        string host = string.IsNullOrWhiteSpace(sandbox.Domain) ? settings.Domain!.Trim() : sandbox.Domain;
        return new Uri(string.Create(
            CultureInfo.InvariantCulture, $"https://{EnvdPort}-{sandbox.SandboxId}.{host}"));
    }

    private static void AddEnvdHeaders(HttpRequestMessage request, AiSandboxOptions settings, AiSandbox sandbox)
    {
        request.Headers.TryAddWithoutValidation("Connect-Protocol-Version", "1");
        request.Headers.TryAddWithoutValidation("E2b-Sandbox-Id", sandbox.SandboxId);
        request.Headers.TryAddWithoutValidation(
            "E2b-Sandbox-Port", EnvdPort.ToString(CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("Keepalive-Ping-Interval", "50");

        if (!string.IsNullOrWhiteSpace(sandbox.EnvdAccessToken))
        {
            request.Headers.TryAddWithoutValidation("X-Access-Token", sandbox.EnvdAccessToken);
        }

        // Older envd expects a basic-auth user. The version it reports decides this, not the vendor
        // name — AGSX reports 0.2.10, which is below the cutoff.
        if (IsOlderEnvd(sandbox.EnvdVersion))
        {
            string credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("user:"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }

        _ = settings;
    }

    /// <summary>
    /// Older envd expects a basic-auth user and refuses a command without one ("no user specified").
    /// An unparseable or unknown version counts as old: the management plane never reports the
    /// version, and guessing "not needed" fails the command while guessing "needed" is harmless.
    /// </summary>
    private static bool IsOlderEnvd(string version) =>
        !Version.TryParse(version, out Version? parsed) || parsed < new Version(0, 4, 0);

    private static byte[] StartEnvelope(string command)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("process");
            writer.WriteStartObject();
            writer.WriteString("cmd", "/bin/bash");
            writer.WritePropertyName("args");
            writer.WriteStartArray();
            writer.WriteStringValue("-l");
            writer.WriteStringValue("-c");
            writer.WriteStringValue(command);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteBoolean("stdin", false);
            writer.WriteEndObject();
        }

        return Frame(stream.ToArray(), endStream: false);
    }

    /// <summary>connect-RPC envelope: one flag byte, a big-endian length, then the message.</summary>
    private static byte[] Frame(byte[] message, bool endStream)
    {
        byte[] envelope = new byte[5 + message.Length];
        envelope[0] = endStream ? (byte)0x02 : (byte)0x00;
        BinaryPrimitives.WriteUInt32BigEndian(envelope.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(envelope, 5);
        return envelope;
    }

    private static async Task<AiCommandResult> ReadResultAsync(Stream stream, CancellationToken cancellationToken)
    {
        StringBuilder stdout = new();
        StringBuilder stderr = new();
        int? exitCode = null;

        byte[] header = new byte[5];
        while (await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false))
        {
            byte flags = header[0];
            int length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1, 4)));
            byte[] payload = new byte[length];
            await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);

            // A zero-length envelope is legal in connect-RPC; parsing it as JSON would throw.
            if (length == 0)
            {
                continue;
            }

            // The end-of-stream envelope carries no command output — but connect-RPC puts its errors
            // in that trailer. Swallowing it turns "auth failed" into an empty "exit -1", which is
            // exactly the wrong place to lose a reason.
            if ((flags & 0x02) != 0)
            {
                using JsonDocument trailer = JsonDocument.Parse(payload);
                if (trailer.RootElement.ValueKind == JsonValueKind.Object
                    && trailer.RootElement.TryGetProperty("error", out JsonElement error))
                {
                    string detail = error.TryGetProperty("message", out JsonElement message)
                        ? message.GetString() ?? error.ToString()
                        : error.ToString();
                    throw new HttpRequestException($"The sandbox refused the command: {detail}");
                }

                break;
            }

            using JsonDocument document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty("event", out JsonElement processEvent))
            {
                continue;
            }

            if (processEvent.TryGetProperty("data", out JsonElement data))
            {
                if (data.TryGetProperty("stdout", out JsonElement outValue))
                {
                    AppendCapped(stdout, Decode(outValue), "stdout");
                }

                if (data.TryGetProperty("stderr", out JsonElement errValue))
                {
                    AppendCapped(stderr, Decode(errValue), "stderr");
                }
            }

            if (processEvent.TryGetProperty("end", out JsonElement end))
            {
                exitCode = ReadExitCode(end);
            }
        }

        // A missing end frame is a broken stream, not a successful command.
        return new AiCommandResult(exitCode ?? -1, stdout.ToString(), stderr.ToString());
    }

    /// <summary>
    /// The vendor reports a command's ending as <c>{"exited":true,"status":"exit status 0"}</c>; E2B
    /// uses a numeric <c>exitCode</c>. Both are accepted, because "compatible" is a spectrum and the
    /// difference is cheap to bridge.
    /// </summary>
    private static int ReadExitCode(JsonElement end)
    {
        if (end.TryGetProperty("exitCode", out JsonElement code))
        {
            return code.GetInt32();
        }

        if (end.TryGetProperty("status", out JsonElement status)
            && status.GetString() is { } text
            && text.LastIndexOf(' ') is int split
            && int.TryParse(text[(split + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        return end.TryGetProperty("exited", out JsonElement exited) && exited.GetBoolean() ? 0 : -1;
    }

    private static string Decode(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
            ? Encoding.UTF8.GetString(Convert.FromBase64String(value.GetString() ?? string.Empty))
            : string.Empty;

    // Tool results ride into the transcript and the model's context, so a chatty script must not be
    // able to blow either up. Per stream, matching the 64 KB a file read is capped at.
    private const int MaxStreamChars = 64 * 1024;

    private static void AppendCapped(StringBuilder target, string chunk, string stream)
    {
        if (target.Length >= MaxStreamChars)
        {
            return;
        }

        if (target.Length + chunk.Length > MaxStreamChars)
        {
            target.Append(chunk, 0, MaxStreamChars - target.Length);
            target.Append("\n[").Append(stream).Append(" truncated]");
            return;
        }

        target.Append(chunk);
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                return read > 0
                    ? throw new InvalidOperationException("The sandbox stream ended mid-envelope.")
                    : false;
            }

            read += n;
        }

        return true;
    }

    private static async Task ThrowFailure(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        throw new HttpRequestException(
            $"The sandbox service answered {(int)response.StatusCode}: {body}",
            inner: null,
            statusCode: response.StatusCode);
    }

    private AiSandboxOptions RequireConfigured()
    {
        AiSandboxOptions settings = Settings;
        return settings.IsConfigured
            ? settings
            : throw new InvalidOperationException(
                "No sandbox is configured. File tools must not be registered when Ai:Sandbox is unset.");
    }
}
