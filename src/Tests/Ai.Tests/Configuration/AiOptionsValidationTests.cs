using System.ComponentModel.DataAnnotations;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Services.Sandboxes;

namespace Ai.Tests.Configuration;

/// <summary>
/// Pins the shape-only validation contract: an unconfigured catalog must be VALID, because this
/// module's ConfigureServices runs in all four hosts (including both DbMigrators) and ValidateOnStart
/// fires while the host boots. Requiring a provider or model here would stop a deployment that simply
/// has not been given AI from starting, migrating or serving its other modules.
/// </summary>
public sealed class AiOptionsValidationTests
{
    private static List<string> Validate(AiOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results.Select(r => r.ErrorMessage ?? string.Empty).ToList();
    }

    private static AiOptions ConfiguredCatalog() => new()
    {
        DefaultModel = "gpt-4o-mini",
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://api.provider.test/v1", ApiKey = "sk-test" },
        },
        Models =
        {
            ["gpt-4o-mini"] = new AiModelOptions
            {
                Provider = "openai",
                Model = "gpt-4o-mini",
                DisplayName = "GPT-4o mini",
                Capabilities = ["streaming", "usage"],
            },
        },
    };

    [Fact]
    public void Validate_Should_Pass_When_Nothing_Is_Configured()
    {
        // The whole point of shape-only validation: an empty Ai section must not stop a host booting.
        Validate(new AiOptions()).ShouldBeEmpty();
    }

    [Fact]
    public void Validate_Should_Pass_When_The_Catalog_Is_Fully_Configured()
    {
        Validate(ConfiguredCatalog()).ShouldBeEmpty();
    }

    [Fact]
    public void Validate_Should_Fail_When_DefaultModel_References_A_Missing_Model()
    {
        var options = new AiOptions { DefaultModel = "ghost" };

        Validate(options).ShouldContain(m => m.Contains("DefaultModel", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Fail_When_A_Model_References_A_Missing_Provider()
    {
        var options = new AiOptions
        {
            Models = { ["m"] = new AiModelOptions { Provider = "ghost", Model = "vendor-m" } },
        };

        Validate(options).ShouldContain(m => m.Contains("Provider", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("azure")]
    [InlineData("ollama")]
    [InlineData("")]
    public void Validate_Should_Fail_When_A_Provider_Type_Is_Not_OpenAi(string type)
    {
        var options = new AiOptions { Providers = { ["p"] = new AiProviderOptions { Type = type } } };

        Validate(options).ShouldContain(m => m.Contains("Type", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Fail_When_Capabilities_Contains_An_Unknown_Value()
    {
        AiOptions options = ConfiguredCatalog();
        options.Models["gpt-4o-mini"].Capabilities = ["streaming", "tools"];

        Validate(options).ShouldContain(m => m.Contains("Capabilities", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Pass_When_Capabilities_Are_Streaming_And_Usage()
    {
        AiOptions options = ConfiguredCatalog();
        options.Models["gpt-4o-mini"].Capabilities = ["streaming", "usage"];

        Validate(options).ShouldBeEmpty();
    }

    [Fact]
    public void Validate_Should_Fail_When_A_Provider_Sets_Both_ApiKey_And_ProtectedApiKey()
    {
        var options = new AiOptions
        {
            Providers =
            {
                ["openai"] = new AiProviderOptions { ApiKey = "sk-plain", ProtectedApiKey = "ciphertext" },
            },
        };

        Validate(options).ShouldContain(m =>
            m.Contains("ApiKey", StringComparison.Ordinal)
            && m.Contains("ProtectedApiKey", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("ftp://provider.test/v1")]
    [InlineData("/v1")]
    public void Validate_Should_Fail_When_A_Provider_Endpoint_Is_Not_An_Absolute_Http_Url(string endpoint)
    {
        var options = new AiOptions { Providers = { ["openai"] = new AiProviderOptions { Endpoint = endpoint } } };

        Validate(options).ShouldContain(m => m.Contains("Endpoint", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://localhost:11434/v1")]
    [InlineData("https://api.provider.test/v1")]
    public void Validate_Should_Pass_When_A_Provider_Endpoint_Is_An_Absolute_Http_Url(string endpoint)
    {
        var options = new AiOptions { Providers = { ["openai"] = new AiProviderOptions { Endpoint = endpoint } } };

        Validate(options).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_Should_Fail_When_A_Model_TimeoutSeconds_Is_Not_Positive(int timeoutSeconds)
    {
        AiOptions options = ConfiguredCatalog();
        options.Models["gpt-4o-mini"].TimeoutSeconds = timeoutSeconds;

        Validate(options).ShouldContain(m => m.Contains("TimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Pass_When_A_Model_TimeoutSeconds_Is_Null()
    {
        AiOptions options = ConfiguredCatalog();
        options.Models["gpt-4o-mini"].TimeoutSeconds = null;

        Validate(options).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(51)]
    public void Validate_Should_Fail_When_Root_MaxIterations_Is_Outside_The_Allowed_Range(int maxIterations)
    {
        Validate(new AiOptions { MaxIterations = maxIterations })
            .ShouldContain(m => m.Contains("MaxIterations", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_Should_Fail_When_Root_TimeoutSeconds_Is_Not_Positive(int timeoutSeconds)
    {
        Validate(new AiOptions { TimeoutSeconds = timeoutSeconds })
            .ShouldContain(m => m.Contains("TimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Fail_When_The_Send_Rate_Limit_Is_Unusable()
    {
        // A non-positive PermitLimit is rejected by FixedWindowRateLimiterOptions when the limiter is
        // built, which would 500 every turn. Catching it here turns that into a startup failure.
        Validate(new AiOptions { SendRateLimit = { PermitLimit = 0 } })
            .ShouldContain(m => m.Contains("PermitLimit", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Fail_When_The_History_Limit_Is_Not_Positive()
    {
        Validate(new AiOptions { HistoryMessageLimit = 0 })
            .ShouldContain(m => m.Contains("HistoryMessageLimit", StringComparison.Ordinal));
    }

    [Fact]
    public void Send_Rate_Limit_Should_Default_Tighter_Than_The_Global_Limiter()
    {
        // The framework's global user cap is 200/60s. An AI turn costs real money and carries a long
        // replayed context, so the module's own default has to be an order of magnitude tighter.
        var options = new AiOptions();

        options.SendRateLimit.PermitLimit.ShouldBe(20);
        options.SendRateLimit.WindowSeconds.ShouldBe(60);
        options.HistoryMessageLimit.ShouldBe(20);
    }

    [Fact]
    public void Validate_Should_Fail_On_A_Negative_Token_Budget_But_Allow_Zero()
    {
        // 0 is the documented "disabled" value, so it must stay legal; a negative one is a typo.
        Validate(new AiOptions { PerUserTokenBudget24h = 0 }).ShouldBeEmpty();
        Validate(new AiOptions { PerUserTokenBudget24h = -1 })
            .ShouldContain(m => m.Contains("PerUserTokenBudget24h", StringComparison.Ordinal));
    }

    [Fact]
    public void Tenant_Lookup_Should_Be_Case_Insensitive()
    {
        // The catalog resolves by the tenant id from the token; configuration authors will not match
        // its casing reliably, so the dictionary has to.
        var options = new AiOptions { Tenants = { ["AcMe"] = new AiTenantOptions { DefaultModel = "m" } } };

        options.Tenants.ContainsKey("acme").ShouldBeTrue();
    }

    [Fact]
    public void Validate_Should_Accept_No_Sandbox_And_Report_It_As_Unconfigured()
    {
        // No sandbox is a legal state: the agent then has no file tools. It must never mean "read the
        // bytes inside the API process instead".
        var options = new AiOptions();

        Validate(options).ShouldBeEmpty();
        options.Sandbox.IsConfigured.ShouldBeFalse();
    }

    [Fact]
    public void Validate_Should_Fail_When_A_Sandbox_Is_Required_But_Absent()
    {
        // The private edition ships Required=true so a deployment sold with file handling fails at
        // deploy time rather than silently lacking the tools.
        Validate(new AiOptions { Sandbox = new AiSandboxOptions { Required = true } })
            .ShouldContain(m => m.Contains("Required is true", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Tolerate_A_Partial_Sandbox_Unless_File_Handling_Was_Promised()
    {
        // Tolerated so every host can boot — the DbMigrator sees the appsettings but never the
        // user-secrets holding the key. The mistake is still visible: no tools register and both
        // the reader's strip and the operator's panel report it.
        Validate(new AiOptions { Sandbox = new AiSandboxOptions { Backend = "agsx", ApiKey = "k" } })
            .ShouldBeEmpty();

        AiSandboxOptions promised = new() { Backend = "agsx", ApiKey = "k", Required = true };
        Validate(new AiOptions { Sandbox = promised })
            .ShouldContain(m => m.Contains("partially configured", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Reject_An_Unknown_Sandbox_Backend()
    {
        Validate(new AiOptions { Sandbox = ConfiguredSandbox("docker") })
            .ShouldContain(m => m.Contains("is unknown", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Reject_A_Sandbox_Domain_That_Carries_A_Scheme()
    {
        AiSandboxOptions sandbox = ConfiguredSandbox("agsx");
        sandbox.Domain = "https://sandbox.test";

        Validate(new AiOptions { Sandbox = sandbox })
            .ShouldContain(m => m.Contains("must be a bare host", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Acquire_A_Fully_Configured_Sandbox()
    {
        AiOptions options = new() { Sandbox = ConfiguredSandbox("agsx") };

        Validate(options).ShouldBeEmpty();
        options.Sandbox.IsConfigured.ShouldBeTrue();
    }

    [Fact]
    public void Sandbox_Defaults_Should_Use_The_Five_Minute_Template_Minimum()
    {
        AiSandboxOptions sandbox = new();

        sandbox.SandboxTimeoutSeconds.ShouldBe(300);
        sandbox.IdleGraceSeconds.ShouldBe(60);
        sandbox.SuspendRetentionSeconds.ShouldBe(300);
    }

    [Theory]
    [InlineData(299)]
    [InlineData(86401)]
    public void Validate_Should_Reject_A_Sandbox_Timeout_Outside_The_Vendor_Range(int seconds)
    {
        AiSandboxOptions sandbox = ConfiguredSandbox("agsx");
        sandbox.SandboxTimeoutSeconds = seconds;
        sandbox.IdleGraceSeconds = 1;

        Validate(new AiOptions { Sandbox = sandbox })
            .ShouldContain(m => m.Contains("SandboxTimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Should_Reject_An_Idle_Grace_That_Outlives_The_Sandbox_Timeout()
    {
        AiSandboxOptions sandbox = ConfiguredSandbox("agsx");
        sandbox.SandboxTimeoutSeconds = 300;
        sandbox.IdleGraceSeconds = 300;

        Validate(new AiOptions { Sandbox = sandbox })
            .ShouldContain(m => m.Contains("IdleGraceSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void SupportsPause_Should_Be_False_Only_For_The_Function_Compute_Backend()
    {
        // Measured, not negotiated: FC answers 403 on pause, so its leases must be kept alive or reaped.
        // Cube is self-hosted with no published profile, so nothing is known and nothing is promised.
        ConfiguredSandbox("agsx").SupportsPause.ShouldBeTrue();
        ConfiguredSandbox("cube").SupportsPause.ShouldBeFalse();
        ConfiguredSandbox("fc").SupportsPause.ShouldBeFalse();
    }

    [Fact]
    public void ResolveCapabilities_Should_Take_The_Backend_Defaults()
    {
        AiSandboxCapabilities agsx = ConfiguredSandbox("agsx").ResolveCapabilities();
        agsx.Pause.ShouldBe(AiSandboxSupport.Supported);
        agsx.Snapshot.ShouldBe(AiSandboxSupport.Supported);
        agsx.Persistent.ShouldBe(AiSandboxSupport.Unknown);

        ConfiguredSandbox("fc").ResolveCapabilities().Pause.ShouldBe(AiSandboxSupport.Absent);
    }

    [Fact]
    public void ResolveCapabilities_Should_Let_An_Operator_Override_Win()
    {
        // The per-backend defaults are recorded guesses; an operator with better information wins.
        AiSandboxOptions sandbox = ConfiguredSandbox("agsx");
        sandbox.Capabilities.Pause = AiSandboxSupport.Absent;

        sandbox.ResolveCapabilities().Pause.ShouldBe(AiSandboxSupport.Absent);
        sandbox.SupportsPause.ShouldBeFalse();
    }

    [Fact]
    public void SupportsPause_Should_Be_False_For_Unknown()
    {
        // "We do not know" must never be relied on as "it works".
        AiSandboxOptions sandbox = ConfiguredSandbox("agsx");
        sandbox.Capabilities.Pause = AiSandboxSupport.Unknown;

        sandbox.ResolveCapabilities().Pause.ShouldBe(AiSandboxSupport.Unknown);
        sandbox.SupportsPause.ShouldBeFalse();
    }

    [Fact]
    public void ForBackend_Should_Leave_An_Unlisted_Backend_Entirely_Unknown()
    {
        AiSandboxCapabilities unknown = AiSandboxCapabilities.ForBackend("something-else");

        unknown.Pause.ShouldBe(AiSandboxSupport.Unknown);
        unknown.Snapshot.ShouldBe(AiSandboxSupport.Unknown);
        unknown.StorageMounts.ShouldBe(AiSandboxSupport.Unknown);
        unknown.MaxConcurrentInstances.ShouldBeNull();
    }

    [Fact]
    public void ControlPlaneBase_Should_Prefer_An_Explicit_ApiUrl()
    {
        // The "api.{domain}" derivation is AGSX's convention. Aliyun requires the base explicitly and
        // will not connect otherwise, so the explicit value must win whenever it is supplied.
        AiSandboxOptions derived = ConfiguredSandbox("agsx");
        derived.ControlPlaneBase.ShouldBe("https://api.sandbox.test");

        AiSandboxOptions explicitBase = ConfiguredSandbox("agsx");
        explicitBase.ApiUrl = "https://api.cn-shanghai.e2b.fc.aliyuncs.com";
        explicitBase.ControlPlaneBase.ShouldBe("https://api.cn-shanghai.e2b.fc.aliyuncs.com");
    }

    [Fact]
    public void Validate_Should_Reject_An_ApiUrl_That_Is_Not_Absolute()
    {
        AiSandboxOptions sandbox = ConfiguredSandbox("agsx");
        sandbox.ApiUrl = "api.sandbox.test";

        Validate(new AiOptions { Sandbox = sandbox })
            .ShouldContain(m => m.Contains("ApiUrl must be an absolute", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_Should_Fail_When_Sandbox_CommandTimeoutSeconds_Is_Not_Positive(int commandTimeoutSeconds)
    {
        // A non-positive limit would hand RunAsync an immediate cancellation on every command — or no
        // bound at all if it were treated as "unset". Both are deployment mistakes, caught at boot.
        AiSandboxOptions sandbox = ConfiguredSandbox("agsx");
        sandbox.CommandTimeoutSeconds = commandTimeoutSeconds;

        Validate(new AiOptions { Sandbox = sandbox })
            .ShouldContain(m => m.Contains("CommandTimeoutSeconds", StringComparison.Ordinal));
    }

    private static AiSandboxOptions ConfiguredSandbox(string backend) => new()
    {
        Backend = backend,
        Domain = "sandbox.test",
        ApiKey = "sbx-test",
        Template = "default",
    };
}