using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Services.Sandboxes;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Spikes;

/// <summary>
/// Pins our own sandbox wire contract against a recording handler: no account, no network.
///
/// The shapes here come from captured AGSX traffic, and the differences from the E2B SDK's
/// assumptions are exactly what these tests exist to hold still — most of all the end-of-command
/// event, where AGSX reports <c>{"exited":true,"status":"exit status 0"}</c> and E2B a numeric
/// <c>exitCode</c>.
/// </summary>
public sealed class SandboxWireTests
{
    private const string Domain = "sandbox.test";
    private const string SandboxId = "sbx-probe-1";

    [Fact]
    public async Task CreateSandbox_should_post_to_the_control_plane_and_read_the_handle()
    {
        using Recorder recorder = new(() => Utf8(CreateResponse()));
        AiSandboxClient client = Client(recorder);

        AiSandbox sandbox = await client.CreateAsync(CancellationToken.None);

        sandbox.SandboxId.ShouldBe(SandboxId);
        sandbox.Alias.ShouldBe("code-test");
        sandbox.EnvdVersion.ShouldBe("0.2.10");

        Recorded request = recorder.Requests[0];
        request.Method.ShouldBe("POST");
        request.Uri!.Host.ShouldBe("api.sandbox.test");
        request.Uri.AbsolutePath.ShouldBe("/sandboxes");

        using JsonDocument body = JsonDocument.Parse(request.Body);
        body.RootElement.GetProperty("templateId").GetString().ShouldBe("base");
        body.RootElement.GetProperty("timeout").GetInt32().ShouldBe(300);
        request.Headers.ShouldContainKey("Authorization");
    }

    [Fact]
    public async Task Renewing_should_target_the_timeout_path_and_releasing_should_delete()
    {
        using Recorder recorder = new(() => Utf8("{}"));
        AiSandboxClient client = Client(recorder);

        await client.RenewAsync(SandboxId, TimeSpan.FromSeconds(600), CancellationToken.None);
        await client.KillAsync(SandboxId, CancellationToken.None);

        recorder.Requests[0].Uri!.AbsolutePath.ShouldBe($"/sandboxes/{SandboxId}/timeout");
        recorder.Requests[1].Method.ShouldBe("DELETE");
    }

    [Fact]
    public async Task Running_a_command_should_use_the_port_prefixed_envd_subdomain()
    {
        // envd is reached as a subdomain of the sandbox root, never as a path on the control plane.
        using Recorder recorder = new(() => EnvdResponse(AgsxEnd));
        AiSandboxClient client = Client(recorder);

        AiCommandResult result = await client.RunAsync(
            new AiSandbox(SandboxId, Domain, "sit-token", "0.2.10", "code-test"),
            "echo hi",
            cancellationToken: CancellationToken.None);

        Recorded request = recorder.Requests[0];
        request.Uri!.Host.ShouldBe($"49983-{SandboxId}.{Domain}");
        request.Uri.AbsolutePath.ShouldBe("/process.Process/Start");
        request.Headers.ShouldContainKey("X-Access-Token");
        request.Headers.ShouldContainKey("E2b-Sandbox-Id");

        result.ExitCode.ShouldBe(0);
        result.Stdout.ShouldContain("hi");
    }

    [Fact]
    public async Task The_end_of_command_event_should_be_read_from_either_vendor_shape()
    {
        // AGSX: {"exited":true,"status":"exit status 0"} — no exitCode at all. E2B: {"exitCode":0}.
        // The community SDK died here, so both spellings are accepted on purpose.
        using Recorder agsx = new(() => EnvdResponse(AgsxEnd));
        (await Client(agsx).RunAsync(
            new AiSandbox(SandboxId, Domain, null, "0.2.10", null), "x", cancellationToken: CancellationToken.None))
            .ExitCode.ShouldBe(0);

        using Recorder e2b = new(() => EnvdResponse("""{"event":{"end":{"exitCode":7}}}"""));
        (await Client(e2b).RunAsync(
            new AiSandbox(SandboxId, Domain, null, "0.4.1", null), "x", cancellationToken: CancellationToken.None))
            .ExitCode.ShouldBe(7);
    }

    [Fact]
    public async Task An_older_envd_should_be_sent_the_basic_auth_user()
    {
        // AGSX reports 0.2.10, below the cutoff where the SDK stopped sending a user. The version
        // decides this, not the vendor's name.
        using Recorder old = new(() => EnvdResponse(AgsxEnd));
        await Client(old).RunAsync(
            new AiSandbox(SandboxId, Domain, null, "0.2.10", null), "x", cancellationToken: CancellationToken.None);
        old.Requests[0].Headers.ShouldContainKey("Authorization");

        using Recorder current = new(() => EnvdResponse(AgsxEnd));
        await Client(current).RunAsync(
            new AiSandbox(SandboxId, Domain, null, "0.4.1", null), "x", cancellationToken: CancellationToken.None);
        current.Requests[0].Headers.ShouldNotContainKey("Authorization");
    }


    [Fact]
    public async Task An_Unknown_Envd_Version_Should_Still_Send_The_User_Header()
    {
        // The management plane never reports the version, and AGSX 0.2.10 refuses a command without
        // it ("no user specified"). Treating unknown as "not needed" fails every command.
        using Recorder unknown = new(() => EnvdResponse(AgsxEnd));
        await Client(unknown).RunAsync(
            new AiSandbox(SandboxId, Domain, null, "", null), "x", cancellationToken: CancellationToken.None);
        unknown.Requests[0].Headers.ShouldContainKey("Authorization");

        using Recorder modern = new(() => EnvdResponse(AgsxEnd));
        await Client(modern).RunAsync(
            new AiSandbox(SandboxId, Domain, null, "0.4.1", null), "x", cancellationToken: CancellationToken.None);
        modern.Requests[0].Headers.ShouldNotContainKey("Authorization");
    }

    [Fact]
    public async Task An_Error_In_The_End_Stream_Trailer_Should_Not_Be_Swallowed()
    {
        // connect-RPC puts its errors in the end-of-stream envelope. Returning "exit -1" with no
        // output hid the real reason — which was that the sandbox wanted a user.
        byte[] error = EnvdResponse(AgsxEnd, endStreamError: true);
        using Recorder recorder = new(() => error);
        AiSandboxClient client = Client(recorder);

        await Should.ThrowAsync<System.Net.Http.HttpRequestException>(() =>
            client.RunAsync(new AiSandbox(SandboxId, Domain, null, "0.2.10", null), "x",
                cancellationToken: CancellationToken.None));
    }

    private static AiSandboxClient Client(Recorder recorder) =>
        new(Options.Create(new AiOptions
        {
            Sandbox = new AiSandboxOptions
            {
                Backend = AiSandboxOptions.AgsxBackend,
                Domain = Domain,
                ApiKey = "sbx-test",
                Template = "base",
                SandboxTimeoutSeconds = 300,
            },
        }), recorder);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private const string AgsxEnd = """{"event":{"end":{"exited":true,"status":"exit status 0"}}}""";

    private static string CreateResponse() => $$"""
    {
      "templateID": "sdt-1",
      "sandboxID": "{{SandboxId}}",
      "clientID": "1",
      "alias": "code-test",
      "envdVersion": "0.2.10",
      "envdAccessToken": "sit-token",
      "domain": "{{Domain}}"
    }
    """;

    /// <summary>Two connect-RPC envelopes: the process output, then the end-of-stream marker.</summary>
    private static byte[] EnvdResponse(string endEvent, bool endStreamError = false)
    {
        byte[] stdout = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { @event = new { data = new { stdout = Convert.ToBase64String(Encoding.UTF8.GetBytes("hi\n")) } } }));
        byte[] end = Encoding.UTF8.GetBytes(endEvent);
        byte[] tail = Encoding.UTF8.GetBytes(
            endStreamError ? "{\"error\":{\"message\":\"no user specified\"}}" : "{}");

        using MemoryStream stream = new();
        Write(stream, stdout, endStream: false);
        Write(stream, end, endStream: false);
        Write(stream, tail, endStream: true);
        return stream.ToArray();

        static void Write(MemoryStream target, byte[] message, bool endStream)
        {
            byte[] envelope = new byte[5 + message.Length];
            envelope[0] = endStream ? (byte)0x02 : (byte)0x00;
            BinaryPrimitives.WriteUInt32BigEndian(envelope.AsSpan(1, 4), (uint)message.Length);
            message.CopyTo(envelope, 5);
            target.Write(envelope);
        }
    }

    private sealed record Recorded(
        string Method,
        Uri? Uri,
        string Body,
        IReadOnlyDictionary<string, string> Headers);

    /// <summary>Hands out the next canned payload and records what the client sent.</summary>
    private sealed class Recorder(Func<byte[]> next) : IHttpClientFactory, IDisposable
    {
        public List<Recorded> Requests { get; } = [];

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public HttpClient CreateClient(string name) => new(new Handler(this, next), disposeHandler: true);
#pragma warning restore CA2000

        public void Dispose()
        {
        }

        private sealed class Handler(Recorder owner, Func<byte[]> next) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content is null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                owner.Requests.Add(new Recorded(
                    request.Method.Method,
                    request.RequestUri,
                    body,
                    request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value))));

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(next()) };
            }
        }
    }
}
