using System.Net.Http.Headers;
using System.Text;
using Ai.Tests.Spikes;
using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Agent;
using FSH.Modules.Ai.Services.Agent.Tools;
using FSH.Modules.Ai.Services.Agent.Extensions;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Spikes;

// WP3 探针：用真实组件（preflight / factory / EF store / history provider / isolation provider）
// 复刻 SendAiAgentEndpoint 的「异步 filter + 同步 selector」形态，验证 body 回绕后宿主仍能读到输入，
// 以及审批挂起与恢复能跨两个 HTTP 请求走通。
#pragma warning disable MAAI001
public sealed class AgentEndpointWiringProbeTests(ITestOutputHelper output)
{
    private const string ToolName = "write_file";
    private const string CallId = "call-1";
    private const string TargetPath = "a.txt";

    [Fact]
    public async Task Approval_should_suspend_and_resume_across_two_requests_through_the_real_wiring()
    {
        AiTestHarness harness = new();
        Guid userId = Guid.CreateVersion7();
        ServiceCollection services = BuildProvider(harness, userId);

        Guid conversationId;
        await using (AiDbContext db = harness.CreateContext())
        {
            var conversation = AiConversation.Create("probe", userId);
            db.AiConversations.Add(conversation);
            await db.SaveChangesAsync();
            conversationId = conversation.Id;
        }

        await using WebApplication app = BuildApp(services, output);
        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using HttpClient http = new() { BaseAddress = new Uri(address) };

        string first = await PostAsync(http, $$"""
            {"threadId":"{{conversationId}}","runId":"run-1","state":{},"tools":[],"context":[],
             "messages":[{"id":"m1","role":"user","content":"write a.txt"}]}
            """, output);
        output.WriteLine("=== FIRST ===");
        output.WriteLine(first);
        first.ShouldContain("\"type\":\"interrupt\"");

        string resumeJson = """
            {"threadId":"THREAD","runId":"run-2","state":{},"tools":[],"context":[],"messages":[],
             "resume":[{"interruptId":"ficc_call-1","status":"resolved","toolCallId":"call-1",
                        "payload":{"approved":true,"toolCall":{"callId":"call-1","name":"write_file","arguments":{"path":"a.txt","content":"hello"}}}}]}
            """.Replace("THREAD", conversationId.ToString(), StringComparison.Ordinal);
        string second = await PostAsync(http, resumeJson, output);
        output.WriteLine("=== SECOND ===");
        output.WriteLine(second);
        second.ShouldContain("\"type\":\"RUN_FINISHED\"");

        await using AiDbContext verify = harness.CreateContext();
        List<AiMessage> rows = [.. verify.AiMessages.Where(m => m.ConversationId == conversationId)];
        rows.ShouldContain(m => m.Role == AiMessageRole.ApprovalRequest);
        rows.ShouldContain(m => m.Content.Contains("Approval granted", StringComparison.Ordinal));

        // The approval really did reach the tool: with no sandbox answering, the tool degrades to a
        // reportable message and that message lands in the transcript as a tool result.
        rows.ShouldContain(m => m.Role == AiMessageRole.Tool
            && m.Content.Contains("Sandbox unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Keyed_session_store_should_be_resolved_once_per_request()
    {
        // A singleton store would capture one tenant for the whole process; scoped is what keeps
        // per-request tenant binding correct.
        AiTestHarness harness = new();
        Guid userId = Guid.CreateVersion7();
        int constructions = 0;
        ServiceCollection services = BuildProvider(harness, userId, () => constructions++);

        Guid conversationId;
        await using (AiDbContext db = harness.CreateContext())
        {
            var conversation = AiConversation.Create("probe", userId);
            db.AiConversations.Add(conversation);
            await db.SaveChangesAsync();
            conversationId = conversation.Id;
        }

        await using WebApplication app = BuildApp(services, output);
        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using HttpClient http = new() { BaseAddress = new Uri(address) };

        string input = $$"""
            {"threadId":"{{conversationId}}","runId":"run-1","state":{},"tools":[],"context":[],
             "messages":[{"id":"m1","role":"user","content":"hello"}]}
            """;
        await PostAsync(http, input, output);
        await PostAsync(http, input, output);

        constructions.ShouldBe(2);
    }

    [Fact]
    public async Task A_refused_run_should_be_an_http_problem_document_not_a_stream_error()
    {
        // The preflight runs in an endpoint filter, before the stream starts, so a refusal keeps
        // its status code instead of arriving as a RUN_ERROR inside a 200 the UI already rendered.
        AiTestHarness harness = new();
        Guid userId = Guid.CreateVersion7();
        ServiceCollection services = BuildProvider(harness, userId);

        await using WebApplication app = BuildApp(services, output);
        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using HttpClient http = new() { BaseAddress = new Uri(address) };

        using HttpRequestMessage request = new(HttpMethod.Post, "/agent")
        {
            Content = new StringContent(
                $$"""{"threadId":"{{Guid.CreateVersion7()}}","runId":"r","state":{},"tools":[],"context":[],"messages":[]}""",
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using HttpResponseMessage response = await http.SendAsync(request);

        ((int)response.StatusCode).ShouldBe(404);
    }

    [Fact]
    public async Task Agui_json_configuration_should_keep_enums_serializing_as_strings()
    {
        // AddAGUIServer configures Http.Json options; the host also registers JsonStringEnumConverter.
        // If the AG-UI configuration replaced it, every enum DTO on the wire would turn into a number.
        AiTestHarness harness = new();
        ServiceCollection services = BuildProvider(harness, Guid.CreateVersion7());
        await using WebApplication app = BuildApp(services, output);

        var jsonOptions = app.Services
            .GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value;
        string serialized = System.Text.Json.JsonSerializer.Serialize(
            AiConversationStatus.Archived, jsonOptions.SerializerOptions);

        serialized.ShouldBe("\"Archived\"");
    }

    [Fact]
    public async Task Denying_an_approval_should_send_a_cancelled_resume_and_not_run_the_tool()
    {
        AiTestHarness harness = new();
        Guid userId = Guid.CreateVersion7();
        ServiceCollection services = BuildProvider(harness, userId);
        Guid conversationId = await SeedConversationAsync(harness, userId);

        await using WebApplication app = BuildApp(services, output);
        await app.StartAsync();
        using HttpClient http = ClientFor(app);

        string first = await PostAsync(http, RunInput(conversationId), output);
        first.ShouldContain("\"type\":\"interrupt\"");

        string denyJson = """
            {"threadId":"THREAD","runId":"run-2","state":{},"tools":[],"context":[],"messages":[],
             "resume":[{"interruptId":"ficc_call-1","status":"cancelled","toolCallId":"call-1",
                        "payload":{"approved":false,"toolCall":{"callId":"call-1","name":"write_file","arguments":{"path":"a.txt","content":"hello"}}}}]}
            """.Replace("THREAD", conversationId.ToString(), StringComparison.Ordinal);
        string second = await PostAsync(http, denyJson, output);
        output.WriteLine("=== DENY ===");
        output.WriteLine(second);

        second.ShouldContain("\"type\":\"RUN_FINISHED\"");
        await using AiDbContext verify = harness.CreateContext();
        List<AiMessage> rows = [.. verify.AiMessages.Where(m => m.ConversationId == conversationId)];

        // A denial never surfaces as ToolApprovalResponseContent: the framework turns it into a
        // tool result carrying the rejection text. The transcript records that.
        rows.ShouldContain(m => m.Content.Contains("Tool call invocation rejected.", StringComparison.Ordinal));

        // The tool body must never have run: a denial stops at the approval gate, so no degraded
        // sandbox result appears in the transcript.
        rows.ShouldNotContain(m => m.Content.Contains("Sandbox unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_caller_from_another_tenant_should_not_reach_the_conversation()
    {
        // Tenant isolation has two layers: the isolation partition on the session key, and the
        // per-tenant database the context binds to. This exercises the whole path over HTTP.
        AiTestHarness harness = new();
        Guid userId = Guid.CreateVersion7();
        Guid conversationId = await SeedConversationAsync(harness, userId);

        ServiceCollection services = BuildProvider(harness, userId, tenantId: AiTestHarness.TenantB);
        await using WebApplication app = BuildApp(services, output);
        await app.StartAsync();
        using HttpClient http = ClientFor(app);

        using HttpRequestMessage request = new(HttpMethod.Post, "/agent")
        {
            Content = new StringContent(RunInput(conversationId), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using HttpResponseMessage response = await http.SendAsync(request);

        ((int)response.StatusCode).ShouldBe(404);
    }

    [Fact]
    public async Task A_chosen_model_should_repin_the_conversation_and_reach_the_ledger()
    {
        // The picker's modelId rides in the run input; the endpoint reads it and the factory pins it.
        // Without this the picker would look functional while the server kept the old model.
        AiTestHarness harness = new();
        Guid userId = Guid.CreateVersion7();
        ServiceCollection services = BuildProvider(harness, userId);
        Guid conversationId = await SeedConversationAsync(harness, userId);

        await using WebApplication app = BuildApp(services, output);
        await app.StartAsync();
        using HttpClient http = ClientFor(app);

        string input = $$"""
            {"threadId":"{{conversationId}}","runId":"run-1","modelId":"probe-model-b","state":{},"tools":[],"context":[],
             "messages":[{"id":"m1","role":"user","content":"hello"}]}
            """;
        string body = await PostAsync(http, input, output);
        body.ShouldContain("\"type\":\"RUN_FINISHED\"");

        await using AiDbContext verify = harness.CreateContext();
        AiConversation conversation = await verify.AiConversations.AsNoTracking()
            .SingleAsync(c => c.Id == conversationId);
        conversation.ModelId.ShouldBe("probe-model-b");

        AiTokenUsage usage = await verify.AiTokenUsages.AsNoTracking()
            .SingleAsync(u => u.ConversationId == conversationId);
        usage.Model.ShouldBe("probe-model-b");
    }

    private static HttpClient ClientFor(WebApplication app)
    {
        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new HttpClient { BaseAddress = new Uri(address) };
    }

    private static string RunInput(Guid conversationId) => $$"""
        {"threadId":"{{conversationId}}","runId":"run-1","state":{},"tools":[],"context":[],
         "messages":[{"id":"m1","role":"user","content":"write a.txt"}]}
        """;

    private static async Task<Guid> SeedConversationAsync(AiTestHarness harness, Guid userId)
    {
        await using AiDbContext db = harness.CreateContext();
        var conversation = AiConversation.Create("probe", userId);
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        return conversation.Id;
    }

    private static ServiceCollection BuildProvider(
        AiTestHarness harness,
        Guid userId,
        Action? onStoreCreated = null,
        string? tenantId = null)
    {
        var services = new ServiceCollection();
        harness.AddAiServices(services, tenantId ?? AiTestHarness.TenantA);

        ICurrentUser currentUser = Substitute.For<ICurrentUser>();
        currentUser.GetUserId().Returns(userId);
        currentUser.GetTenant().Returns(tenantId ?? AiTestHarness.TenantA);
        IUserService userService = Substitute.For<IUserService>();
        userService.HasPermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);

        AiOptions options = new()
        {
            DefaultModel = "probe-model",
            Providers = { ["openai"] = new AiProviderOptions { Endpoint = "https://probe.invalid/v1", ApiKey = "sk-probe" } },
            Models =
            {
                ["probe-model"] = new AiModelOptions { Provider = "openai", Model = "probe-model", DisplayName = "Probe" },
                ["probe-model-b"] = new AiModelOptions { Provider = "openai", Model = "probe-model-b", DisplayName = "Probe B" },
            },

            // A sandbox is configured so the capability gate registers the real file tools. The
            // handler below never answers, so a tool degrades to "Sandbox unavailable" — enough to
            // prove interrupt -> resume -> tool invoked -> result recorded without a live sandbox.
            Sandbox = new AiSandboxOptions
            {
                Backend = AiSandboxOptions.AgsxBackend,
                Domain = "sandbox.probe.invalid",
                ApiKey = "sbx-probe",
                Template = "base",
            },
        };

        services.AddSingleton(currentUser);
        services.AddSingleton(userService);
        services.AddSingleton(Options.Create(options));
        services.AddSingleton<IAiSecretProtector>(new AiSecretProtector(new EphemeralDataProtectionProvider()));
        services.AddSingleton(new AiChatClientFactory(
            Options.Create(options),
            new AiSecretProtector(new EphemeralDataProtectionProvider()),
            Substitute.For<ILogger<AiChatClientFactory>>(),
            _ => new ScriptedChatClient(ToolName, CallId, TargetPath)));
        services.AddScoped<AiModelAccessService>();
        services.AddScoped<AiAgentSessionContext>();
        services.AddScoped<AiTranscriptWriter>();
        services.AddScoped<AiChatHistoryProvider>();
        services.AddScoped<FSH.Modules.Ai.Contracts.RuntimeSettings.IAiRuntimeSettingsProvider>(
            _ => new FSH.Modules.Ai.Services.RuntimeSettings.AiOptionsRuntimeSettingsProvider(Options.Create(options)));
        services.AddScoped<IAiAgentFactory, AiAgentFactory>();
        services.AddScoped<AiAgentRunPreflight>();
        services.AddSingleton<AiExtensionCatalog>();
        services.AddScoped<AiExtensionRuntime>();
        services.AddScoped<AgentIsolationKeyProvider, AiAgentIsolationKeyProvider>();
        services.AddSingleton(Substitute.For<Mediator.IMediator>());
        services.AddHttpClient(AiSandboxClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new UnansweredHandler());
        services.AddScoped<AiSandboxClient>();
        services.AddScoped<FSH.Modules.Ai.Services.Sandboxes.Lifecycle.IAiSandboxLifecycle,
            FSH.Modules.Ai.Services.Sandboxes.Lifecycle.SandboxLifecycle>();
        services.AddScoped<AiSandboxLeaseStore>();
        services.AddScoped<AiAgentSessionContext>();
        services.AddScoped<AgentTools>();
        services.AddKeyedScoped<AgentSessionStore>(
            AiAgentFactory.AgentName,
            (sp, _) =>
            {
                onStoreCreated?.Invoke();
                return new AiAgentSessionStore(
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<Finbuckle.MultiTenant.Abstractions.IMultiTenantContextAccessor<FSH.Framework.Shared.Multitenancy.AppTenantInfo>>(),
                    sp.GetRequiredService<AiAgentSessionContext>());
            });

        return services;
    }

    private static WebApplication BuildApp(IServiceCollection services, ITestOutputHelper output)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
#pragma warning disable CA2000 // Ownership transfers to the logging infrastructure.
        builder.Logging.AddProvider(new OutputLoggerProvider(output));
#pragma warning restore CA2000
        foreach (ServiceDescriptor descriptor in services)
        {
            builder.Services.Add(descriptor);
        }

        builder.Services.AddAGUIServer();
        // The real host maps CustomException to RFC 9457 through UseHeroCore's handler. Without it
        // a refusal would surface as a bare 500 and the probe would assert the wrong contract.
        builder.Services.AddLocalization();
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<FSH.Framework.Web.Exceptions.GlobalExceptionHandler>();
        WebApplication app = builder.Build();
        app.UseExceptionHandler();

        // Mirrors AiModule.ConfigureMiddleware: buffer before the host's filter drains the body.
        app.Use(async (context, next) =>
        {
            context.Request.EnableBuffering();
            await next(context);
        });

        app.MapAGUIServer("/agent", context =>
                context.Items["fsh.ai.agent"] as AIAgent
                    ?? throw new InvalidOperationException("preflight did not run"))
            .AddEndpointFilter(async (context, next) =>
            {
                HttpContext http = context.HttpContext;
                http.Request.EnableBuffering();
                if (http.Request.Body.CanSeek)
                {
                    http.Request.Body.Position = 0;
                }

                string body;
                using (var reader = new StreamReader(http.Request.Body, leaveOpen: true))
                {
                    body = await reader.ReadToEndAsync();
                }

                http.Request.Body.Position = 0;
                using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body);
                Guid id = Guid.Parse(document.RootElement.GetProperty("threadId").GetString()!);
                bool isResume = document.RootElement.TryGetProperty("resume", out System.Text.Json.JsonElement resume)
                    && resume.GetArrayLength() > 0;

                AiAgentRunPreflight preflight = http.RequestServices.GetRequiredService<AiAgentRunPreflight>();
                AiConversation conversation = await preflight.RunAsync(id, isResume, http.RequestAborted);
                string? modelId = document.RootElement.TryGetProperty("modelId", out System.Text.Json.JsonElement model)
                    && model.ValueKind == System.Text.Json.JsonValueKind.String
                        ? model.GetString()
                        : null;
                IAiAgentFactory factory = http.RequestServices.GetRequiredService<IAiAgentFactory>();
                http.Items["fsh.ai.agent"] = await factory.CreateAsync(conversation, modelId, http.RequestAborted);
                return await next(context);
            });

        return app;
    }

    private static async Task<string> PostAsync(HttpClient http, string json, ITestOutputHelper output)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/agent")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        output.WriteLine($"=== STATUS {(int)response.StatusCode} ===");
        return body;
    }

    /// <summary>
    /// Never answers the sandbox control plane. The tool therefore degrades to a reportable message,
    /// which is what the approval tests need: they pin interrupt - resume - tool invoked - result
    /// recorded, not the sandbox's own wire format (that needs a real endpoint).
    /// </summary>
    private sealed class UnansweredHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    private sealed class OutputLoggerProvider(ITestOutputHelper output) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new OutputLogger(output, categoryName);

        public void Dispose()
        {
        }

        private sealed class OutputLogger(ITestOutputHelper output, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                output.WriteLine($"[{logLevel}] {category}: {formatter(state, exception)}");
                if (exception is not null)
                {
                    output.WriteLine(exception.ToString());
                }
            }
        }
    }
}
#pragma warning restore MAAI001