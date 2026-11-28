using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Text;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Services.Sandboxes;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Services.Sandboxes;

/// <summary>
/// The execution hop has no resilience pipeline, so RunAsync bounds itself. These pin the contracts
/// that follow: a command is killed at its limit and reported as a timeout (never retried, and a
/// caller cancellation is never mistaken for one), and no output stream can outgrow the cap.
/// </summary>
public sealed class AiSandboxClientTests
{
    private static readonly AiSandbox Sandbox = new("sbx-1", "sandbox.test", "sit-1", "0.2.10", null);

    [Fact]
    public async Task A_Command_Exceeding_Its_Limit_Is_Killed_As_A_Timeout_And_Never_Retried()
    {
        CountingFactory factory = new(new HangingStream());
        AiSandboxClient client = new(Options.Create(Settings(commandTimeoutSeconds: 1)), factory);

        TimeoutException timeout = await Should.ThrowAsync<TimeoutException>(
            () => client.RunAsync(Sandbox, "echo hi", cancellationToken: CancellationToken.None));

        timeout.Message.ShouldContain("1s");
        factory.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task A_Caller_Cancellation_Is_Not_Reported_As_A_Timeout()
    {
        // The user aborting the turn and the command running long are different events; only the
        // first must surface as cancellation, or an aborted turn reads as a tool failure.
        AiSandboxClient client = new(Options.Create(Settings(commandTimeoutSeconds: 300)), new CountingFactory(new HangingStream()));
        using CancellationTokenSource caller = new();
        caller.CancelAfter(TimeSpan.FromMilliseconds(200));

        await Should.ThrowAsync<OperationCanceledException>(
            () => client.RunAsync(Sandbox, "echo hi", cancellationToken: caller.Token));
    }

    [Fact]
    public async Task No_Output_Stream_Outgrows_The_Cap_And_The_Exit_Code_Survives()
    {
        string stdout = new('a', 100_000);
        string stderr = new('b', 100_000);
        // Wire shape per the captured traffic: the end event rides a data frame, and the end-stream
        // frame is an empty trailer (legal in connect-RPC, and it must not disturb the exit code).
        byte[] body =
        [
            .. Frame(endStream: false, "{\"event\":{\"data\":{\"stdout\":\"" + B64(stdout) + "\"}}}"),
            .. Frame(endStream: false, "{\"event\":{\"data\":{\"stderr\":\"" + B64(stderr) + "\"}}}"),
            .. Frame(endStream: false, "{\"event\":{\"end\":{\"exited\":true,\"status\":\"exit status 0\"}}}"),
            0x02, 0x00, 0x00, 0x00, 0x00,
        ];
        AiSandboxClient client = new(Options.Create(Settings(commandTimeoutSeconds: 120)), new CountingFactory(new MemoryStream(body)));

        AiCommandResult result = await client.RunAsync(Sandbox, "echo hi", cancellationToken: CancellationToken.None);

        result.ExitCode.ShouldBe(0);
        result.Stdout.ShouldEndWith("[stdout truncated]");
        result.Stderr.ShouldEndWith("[stderr truncated]");
        result.Stdout.Length.ShouldBeLessThan(66_000);
        result.Stderr.Length.ShouldBeLessThan(66_000);
    }

    [Fact]
    public async Task An_Oversized_Envd_Frame_Should_Be_Rejected_Before_Allocating_Its_Payload()
    {
        byte[] body = new byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(1, 4), (uint)AiSandboxClient.MaxFrameBytes + 1);
        AiSandboxClient client = new(Options.Create(Settings(commandTimeoutSeconds: 120)), new CountingFactory(new MemoryStream(body)));

        InvalidDataException exception = await Should.ThrowAsync<InvalidDataException>(
            () => client.RunAsync(Sandbox, "echo hi", cancellationToken: CancellationToken.None));

        exception.Message.ShouldContain("frame");
    }

    [Fact]
    public async Task UploadFile_Should_Use_Envd_Multipart_With_Encoded_Path_User_And_Auth()
    {
        RecordingFactory factory = new(async (request, cancellationToken) =>
        {
            request.Method.ShouldBe(HttpMethod.Post);
            request.RequestUri!.AbsolutePath.ShouldBe("/files");
            request.RequestUri.Query.ShouldBe("?path=%2Fhome%2Fuser%2Ffile.docx&username=user");
            request.Headers.GetValues("X-Access-Token").Single().ShouldBe("sit-1");
            request.Headers.Authorization!.Scheme.ShouldBe("Basic");
            request.Content!.Headers.ContentType!.MediaType.ShouldBe("multipart/form-data");

            string body = await request.Content.ReadAsStringAsync(cancellationToken);
            body.ShouldContain("name=file");
            body.ShouldContain("docx-content");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json"),
            };
        });
        AiSandboxClient client = new(Options.Create(Settings(commandTimeoutSeconds: 120)), factory);
        using MemoryStream content = new(Encoding.UTF8.GetBytes("docx-content"));

        await client.UploadFileAsync(Sandbox, "/home/user/file.docx", content, content.Length);

        factory.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task DownloadFile_Should_Stream_Content_And_Close_Its_Response()
    {
        RecordingFactory factory = new((request, cancellationToken) =>
        {
            request.Method.ShouldBe(HttpMethod.Get);
            request.RequestUri!.AbsolutePath.ShouldBe("/files");
            request.RequestUri.Query.ShouldBe("?path=%2Fhome%2Fuser%2Fartifact.bin&username=user");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3, 4]),
            });
        });
        AiSandboxClient client = new(Options.Create(Settings(commandTimeoutSeconds: 120)), factory);

        using MemoryStream copy = new();
        await client.DownloadFileAsync(
            Sandbox,
            "/home/user/artifact.bin",
            async (file, token) =>
            {
                file.ContentLength.ShouldBe(4);
                await file.Content.CopyToAsync(copy, token);
            },
            TestContext.Current.CancellationToken);

        copy.ToArray().ShouldBe([1, 2, 3, 4]);
    }

    [Fact]
    public async Task UploadFile_Should_Reject_A_Known_Oversize_File_Before_Sending()
    {
        RecordingFactory factory = new((_, _) => throw new InvalidOperationException("must not send"));
        AiSandboxClient client = new(Options.Create(Settings(commandTimeoutSeconds: 120)), factory);
        using MemoryStream content = new();

        await Should.ThrowAsync<InvalidDataException>(
            () => client.UploadFileAsync(Sandbox, "/home/user/large.bin", content, AiSandboxClient.MaxFileBytes + 1));

        factory.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task DownloadFile_Should_Apply_Its_Timeout_While_Streaming()
    {
        AiSandboxClient client = new(
            Options.Create(Settings(commandTimeoutSeconds: 120, fileTransferTimeoutSeconds: 1)),
            new RecordingFactory((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new HangingStream()),
            })));

        await Should.ThrowAsync<TimeoutException>(() => client.DownloadFileAsync(
            Sandbox,
            "/home/user/slow.bin",
            (file, token) => file.Content.CopyToAsync(Stream.Null, token),
            CancellationToken.None));
    }

    [Fact]
    public async Task DownloadFile_Should_Not_Report_Caller_Cancellation_As_A_Timeout()
    {
        AiSandboxClient client = new(
            Options.Create(Settings(commandTimeoutSeconds: 120)),
            new RecordingFactory((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new HangingStream()),
            })));
        using CancellationTokenSource caller = new();
        caller.CancelAfter(TimeSpan.FromMilliseconds(200));

        await Should.ThrowAsync<OperationCanceledException>(() => client.DownloadFileAsync(
            Sandbox,
            "/home/user/slow.bin",
            (file, token) => file.Content.CopyToAsync(Stream.Null, token),
            caller.Token));
    }

    private static AiOptions Settings(int commandTimeoutSeconds, int fileTransferTimeoutSeconds = 120) => new()
    {
        Sandbox = new AiSandboxOptions
        {
            Backend = AiSandboxOptions.AgsxBackend,
            Domain = "sandbox.test",
            ApiKey = "sbx-test",
            Template = "base",
            CommandTimeoutSeconds = commandTimeoutSeconds,
            FileTransferTimeoutSeconds = fileTransferTimeoutSeconds,
        },
    };

    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static byte[] Frame(bool endStream, string json)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] envelope = new byte[5 + payload.Length];
        envelope[0] = endStream ? (byte)0x02 : (byte)0x00;
        BinaryPrimitives.WriteUInt32BigEndian(envelope.AsSpan(1, 4), (uint)payload.Length);
        payload.CopyTo(envelope, 5);
        return envelope;
    }

    private sealed class RecordingFactory(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : IHttpClientFactory
    {
        public int Calls { get; private set; }

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public HttpClient CreateClient(string name) => new(new Handler(this, respond), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class Handler(
            RecordingFactory owner,
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                owner.Calls++;
                return respond(request, cancellationToken);
            }
        }
    }

    /// <summary>Answers every request with the given stream body; counts how often it was asked.</summary>
    private sealed class CountingFactory(Stream body) : IHttpClientFactory
    {
        public int Calls { get; private set; }

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public HttpClient CreateClient(string name) => new(new CountingHandler(this, body), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class CountingHandler(CountingFactory owner, Stream body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                owner.Calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(body),
                });
            }
        }
    }
}

/// <summary>A response body that never produces a byte, so only the command limit can end it.</summary>
internal sealed class HangingStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return 0;
    }

    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
