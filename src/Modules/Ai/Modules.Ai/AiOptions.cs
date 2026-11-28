using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using FSH.Framework.Web.RateLimiting;
using FSH.Modules.Ai.Exceptions;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services.Sandboxes;

namespace FSH.Modules.Ai;

/// <summary>
/// Configuration for the Ai module, bound from the <c>Ai</c> section of appsettings.json.
///
/// <para>
/// Validation here is <b>shape-only</b>. Nothing is <c>[Required]</c>, because this module's
/// <c>ConfigureServices</c> runs in all four hosts — including both DbMigrators, which link the Api
/// hosts' appsettings — and <c>ValidateOnStart</c> fires while the host boots. A deployment that has
/// not been given an AI provider must still start, migrate and serve every other module; asking it
/// for AI is what fails, at request time, with a localized <c>AiNotConfiguredException</c>.
/// </para>
///
/// <para>
/// This phase is a <b>platform-level catalog</b>: <see cref="Providers"/> holds one or more
/// OpenAI-compatible vendors and <see cref="Models"/> holds product-level model ids that each pin a
/// provider and a vendor model string. A conversation stores only a catalog model id; a tenant only
/// chooses a default model id and instructions. Configuration is the single source of truth — there
/// is no database-stored key and no tenant-supplied key, and changes ship by redeploying.
/// </para>
///
/// <para>
/// A provider key may be supplied either as plaintext <see cref="AiProviderOptions.ApiKey"/> (a
/// development convenience) or as <see cref="AiProviderOptions.ProtectedApiKey"/>, which is ciphertext
/// produced by <c>IAiSecretProtector</c> and safe to keep in source control or a config service.
/// Setting both is rejected — an operator who did that almost certainly meant one of them.
/// </para>
/// </summary>
public sealed class AiOptions : IValidatableObject
{
    /// <summary>Configuration section this class binds to.</summary>
    public const string SectionName = "Ai";

    /// <summary>Only provider type this phase accepts. Azure/Ollama land in a later version.</summary>
    public const string OpenAiProviderType = "openai";

    /// <summary>
    /// How many prior messages are replayed to the provider as context. A bound is required: an
    /// unbounded transcript eventually exceeds the model's context window and every turn starts failing.
    /// </summary>
    public int HistoryMessageLimit { get; set; } = 20;

    /// <summary>
    /// Per-user cap on starting a turn. Much tighter than the framework's global limiter (200/user/60s)
    /// because one AI turn costs real money and can carry a long replayed context, so a request-count
    /// cap on the cheap global policy does not bound spend.
    ///
    /// Registered as an ASP.NET named policy, so it is only enforced while
    /// <c>RateLimitingOptions:Enabled</c> is true — that is on in the SaaS Production config and off in
    /// Development and in the private edition's shipped appsettings. <see cref="PerUserTokenBudget24h"/>
    /// is the bound that does not depend on that switch.
    /// </summary>
    public FixedWindowPolicyOptions SendRateLimit { get; set; } = new() { PermitLimit = 20 };

    /// <summary>
    /// Rolling-24h ceiling on input+output tokens per user per tenant, enforced by the module itself so
    /// it holds regardless of <c>RateLimitingOptions:Enabled</c>. This is the control that actually
    /// bounds spend: a turn cap alone would still allow tens of thousands of long-context turns a day.
    /// Set to 0 to disable (e.g. when the operator meters AI through Billing instead).
    /// </summary>
    public long PerUserTokenBudget24h { get; set; } = 1_000_000;

    /// <summary>Platform default system prompt. A tenant's non-empty <see cref="AiTenantOptions.Instructions"/> overrides it.</summary>
    public string? Instructions { get; set; }

    /// <summary>Platform default per-request provider timeout. A model's <see cref="AiModelOptions.TimeoutSeconds"/> overrides it.</summary>
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>Platform agent iteration cap, fed to the harness's per-request function-invocation limit.</summary>
    public int MaxIterations { get; set; } = Contracts.RuntimeSettings.AiRuntimeSettingsLimits.DefaultIterations;

    /// <summary>
    /// Platform default catalog model id. When non-empty it must be a key in <see cref="Models"/>.
    /// Empty means "no platform default"; a tenant default or a conversation pin can still supply one.
    /// </summary>
    public string? DefaultModel { get; set; }

    /// <summary>
    /// Provider catalog keyed by a stable provider id (lowercase-hyphen). Every entry must be
    /// <c>Type = "openai"</c> this phase. An empty catalog is valid — the host simply has no AI.
    /// </summary>
    public Dictionary<string, AiProviderOptions> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Model catalog keyed by a stable, product-level model id. A conversation stores only this id;
    /// the vendor model string handed to the provider lives in <see cref="AiModelOptions.Model"/> and
    /// never reaches a client. An empty catalog is valid.
    /// </summary>
    public Dictionary<string, AiModelOptions> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-tenant overrides keyed by tenant id: a default model id and instructions only.</summary>
    public Dictionary<string, AiTenantOptions> Tenants { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The isolated environment the agent's file and script tools run in. Unset means the agent has no
    /// file tools at all — never a fallback to reading bytes inside this process.
    /// </summary>
    public AiSandboxOptions Sandbox { get; set; } = new();

    /// <summary>Built-in AI extension packs. Individual packs are enabled or disabled by the operator.</summary>
    public AiExtensionOptions Extensions { get; set; } = new();

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (HistoryMessageLimit <= 0)
        {
            yield return new ValidationResult(
                $"{SectionName}:HistoryMessageLimit must be greater than 0.", [nameof(HistoryMessageLimit)]);
        }

        if (TimeoutSeconds <= 0)
        {
            yield return new ValidationResult(
                $"{SectionName}:TimeoutSeconds must be greater than 0.", [nameof(TimeoutSeconds)]);
        }

        if (MaxIterations < Contracts.RuntimeSettings.AiRuntimeSettingsLimits.MinimumIterations
            || MaxIterations > Contracts.RuntimeSettings.AiRuntimeSettingsLimits.MaximumIterations)
        {
            yield return new ValidationResult(
                $"{SectionName}:MaxIterations must be between {Contracts.RuntimeSettings.AiRuntimeSettingsLimits.MinimumIterations} and {Contracts.RuntimeSettings.AiRuntimeSettingsLimits.MaximumIterations}.",
                [nameof(MaxIterations)]);
        }

        // Fail at startup rather than at request time: FixedWindowRateLimiterOptions rejects a
        // non-positive PermitLimit when the limiter is built, which would otherwise 500 every turn.
        if (SendRateLimit is null)
        {
            yield return new ValidationResult($"{SectionName}:SendRateLimit must be an object.", [nameof(SendRateLimit)]);
        }
        else
        {
            if (SendRateLimit.PermitLimit <= 0)
            {
                yield return new ValidationResult(
                    $"{SectionName}:SendRateLimit:PermitLimit must be greater than 0.", [$"{nameof(SendRateLimit)}.{nameof(SendRateLimit.PermitLimit)}"]);
            }

            if (SendRateLimit.WindowSeconds <= 0)
            {
                yield return new ValidationResult(
                    $"{SectionName}:SendRateLimit:WindowSeconds must be greater than 0.", [$"{nameof(SendRateLimit)}.{nameof(SendRateLimit.WindowSeconds)}"]);
            }
        }

        if (PerUserTokenBudget24h < 0)
        {
            yield return new ValidationResult(
                $"{SectionName}:PerUserTokenBudget24h must not be negative; use 0 to disable.",
                [nameof(PerUserTokenBudget24h)]);
        }

        if (!string.IsNullOrWhiteSpace(DefaultModel) && !Models.ContainsKey(DefaultModel))
        {
            yield return new ValidationResult(
                $"{SectionName}:DefaultModel '{DefaultModel}' is not a key in Models.", [nameof(DefaultModel)]);
        }

        foreach (KeyValuePair<string, AiProviderOptions> entry in Providers)
        {
            string providerId = entry.Key;
            AiProviderOptions provider = entry.Value;
            string path = $"{SectionName}:Providers:{providerId}";
            string member = $"Providers[{providerId}]";

            if (provider is null)
            {
                yield return new ValidationResult($"{path} must be an object, not null.", [member]);
                continue;
            }

            if (!string.Equals(provider.Type, OpenAiProviderType, StringComparison.OrdinalIgnoreCase))
            {
                yield return new ValidationResult(
                    $"{path}:Type must be '{OpenAiProviderType}'; other providers are not supported yet.", [member]);
            }

            if (!string.IsNullOrWhiteSpace(provider.Endpoint) && !IsAbsoluteHttpUrl(provider.Endpoint))
            {
                yield return new ValidationResult($"{path}:Endpoint must be an absolute http(s) URL.", [member]);
            }

            if (!string.IsNullOrWhiteSpace(provider.ApiKey) && !string.IsNullOrWhiteSpace(provider.ProtectedApiKey))
            {
                yield return new ValidationResult(
                    $"{path} sets both ApiKey and ProtectedApiKey; supply exactly one.", [member]);
            }
        }

        foreach (KeyValuePair<string, AiModelOptions> entry in Models)
        {
            string modelId = entry.Key;
            AiModelOptions model = entry.Value;
            string path = $"{SectionName}:Models:{modelId}";
            string member = $"Models[{modelId}]";

            if (model is null)
            {
                yield return new ValidationResult($"{path} must be an object, not null.", [member]);
                continue;
            }

            if (string.IsNullOrWhiteSpace(model.Provider) || !Providers.ContainsKey(model.Provider))
            {
                yield return new ValidationResult(
                    $"{path}:Provider '{model.Provider}' is not a key in Providers.", [member]);
            }

            if (model.TimeoutSeconds is <= 0)
            {
                yield return new ValidationResult($"{path}:TimeoutSeconds must be greater than 0.", [member]);
            }

            foreach (string capability in model.Capabilities)
            {
                if (!string.Equals(capability, "streaming", StringComparison.Ordinal)
                    && !string.Equals(capability, "usage", StringComparison.Ordinal))
                {
                    yield return new ValidationResult(
                        $"{path}:Capabilities contains unknown value '{capability}'; only 'streaming' and 'usage' are allowed.", [member]);
                }
            }
        }

        foreach (KeyValuePair<string, AiTenantOptions> entry in Tenants)
        {
            if (entry.Value is null)
            {
                yield return new ValidationResult(
                    $"{SectionName}:Tenants:{entry.Key} must be an object, not null.", [$"Tenants[{entry.Key}]"]);
            }
        }

        foreach (ValidationResult result in ValidateSandbox())
        {
            yield return result;
        }
    }

    private IEnumerable<ValidationResult> ValidateSandbox()
    {
        const string path = $"{SectionName}:Sandbox";
        AiSandboxOptions sandbox = Sandbox;

        if (sandbox is null)
        {
            yield return new ValidationResult($"{path} must be an object, not null.", [nameof(Sandbox)]);
            yield break;
        }

        // A half-filled section is a deployment mistake. It is fatal only where the deployment
        // promised file handling, because this validation must still let all four hosts boot — the
        // DbMigrator links the API's appsettings but never its user-secrets, so it legitimately sees
        // three of four fields. Where it is not fatal the mistake is still visible: no file tools
        // register, the reader's status strip says so, and the operator's panel reports it.
        int supplied = new[] { sandbox.Backend, sandbox.Domain, sandbox.ApiKey, sandbox.Template }
            .Count(value => !string.IsNullOrWhiteSpace(value));

        if (supplied == 0)
        {
            if (sandbox.Required)
            {
                yield return new ValidationResult(
                    $"{path}:Required is true but no sandbox is configured. Set Backend, Domain, ApiKey and Template, "
                    + "or set Required to false to run without file tools.",
                    [nameof(Sandbox)]);
            }

            yield break;
        }

        if (supplied != 4)
        {
            if (sandbox.Required)
            {
                yield return new ValidationResult(
                    $"{path} is partially configured; Backend, Domain, ApiKey and Template must all be set together.",
                    [nameof(Sandbox)]);
            }

            yield break;
        }

        if (!AiSandboxOptions.KnownBackends.Contains(sandbox.Backend!.Trim()))
        {
            yield return new ValidationResult(
                $"{path}:Backend '{sandbox.Backend}' is unknown; use one of {string.Join(", ", AiSandboxOptions.KnownBackends)}.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.Backend)}"]);
        }

        if (!IsSandboxHost(sandbox.Domain!.Trim()))
        {
            yield return new ValidationResult(
                $"{path}:Domain must be a bare host such as 'ap-guangzhou.tencentags.com', without scheme or path.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.Domain)}"]);
        }

        if (sandbox.ApiUrl is not null && !IsAbsoluteHttpUrl(sandbox.ApiUrl.Trim()))
        {
            yield return new ValidationResult(
                $"{path}:ApiUrl must be an absolute http or https URL when supplied.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.ApiUrl)}"]);
        }

        if (sandbox.SandboxTimeoutSeconds is < 300 or > 86400)
        {
            yield return new ValidationResult(
                $"{path}:SandboxTimeoutSeconds must be between 300 and 86400 seconds for the configured sandbox template.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.SandboxTimeoutSeconds)}"]);
        }

        if (sandbox.IdleGraceSeconds <= 0)
        {
            yield return new ValidationResult(
                $"{path}:IdleGraceSeconds must be greater than 0.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.IdleGraceSeconds)}"]);
        }

        if (sandbox.IdleGraceSeconds >= sandbox.SandboxTimeoutSeconds)
        {
            yield return new ValidationResult(
                $"{path}:IdleGraceSeconds must be shorter than SandboxTimeoutSeconds.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.IdleGraceSeconds)}"]);
        }

        if (sandbox.SuspendRetentionSeconds <= 0)
        {
            yield return new ValidationResult(
                $"{path}:SuspendRetentionSeconds must be greater than 0.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.SuspendRetentionSeconds)}"]);
        }

        if (sandbox.CommandTimeoutSeconds <= 0)
        {
            yield return new ValidationResult(
                $"{path}:CommandTimeoutSeconds must be greater than 0.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.CommandTimeoutSeconds)}"]);
        }

        if (sandbox.FileTransferTimeoutSeconds <= 0)
        {
            yield return new ValidationResult(
                $"{path}:FileTransferTimeoutSeconds must be greater than 0.",
                [$"{nameof(Sandbox)}.{nameof(AiSandboxOptions.FileTransferTimeoutSeconds)}"]);
        }
    }

    private static bool IsSandboxHost(string candidate) =>
        !candidate.Contains("://", StringComparison.Ordinal)
        && !candidate.Contains('/', StringComparison.Ordinal)
        && Uri.TryCreate($"https://{candidate}", UriKind.Absolute, out Uri? uri)
        && uri.Host.Contains('.', StringComparison.Ordinal);

    private static bool IsAbsoluteHttpUrl(string candidate) =>
        Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// The tenant's override entry, or null when there is none. Shared by the client factory, the chat
    /// service and the model catalog so they cannot disagree about which tenant config applies.
    /// </summary>
    public AiTenantOptions? ResolveTenant(string? tenantId) =>
        !string.IsNullOrWhiteSpace(tenantId) && Tenants.TryGetValue(tenantId, out AiTenantOptions? tenant)
            ? tenant
            : null;

    /// <summary>The catalog model entry for <paramref name="modelId"/>, or null when it is absent.</summary>
    public AiModelOptions? ResolveModel(string? modelId) =>
        !string.IsNullOrWhiteSpace(modelId) && Models.TryGetValue(modelId, out AiModelOptions? model)
            ? model
            : null;

    /// <summary>The provider entry a catalog model points at, or null when the model or provider is absent.</summary>
    public AiProviderOptions? ResolveProvider(AiModelOptions? model) =>
        model is not null
        && !string.IsNullOrWhiteSpace(model.Provider)
        && Providers.TryGetValue(model.Provider, out AiProviderOptions? provider)
            ? provider
            : null;

    /// <summary>
    /// The effective catalog model id: a conversation pin wins, then the tenant default, then the
    /// platform default. Returns null when none of the three supplies one. Pure lookup — the caller
    /// decides whether a null or a drifted pin is a 503, so the factory and the service share one chain.
    /// </summary>
    public string? ResolveEffectiveModelId(string? conversationModelId, string? tenantId)
    {
        if (!string.IsNullOrWhiteSpace(conversationModelId))
        {
            return conversationModelId;
        }

        AiTenantOptions? tenant = ResolveTenant(tenantId);
        if (!string.IsNullOrWhiteSpace(tenant?.DefaultModel))
        {
            return tenant.DefaultModel;
        }

        return string.IsNullOrWhiteSpace(DefaultModel) ? null : DefaultModel;
    }

    /// <summary>
    /// Whether a catalog model id can actually serve a turn: the model exists and its provider supplies
    /// both an endpoint and a key (plaintext or protected). Used by the model catalog filter and the
    /// create-conversation validator so the two agree on what "configured" means.
    /// </summary>
    public bool IsConfigured(string? modelId)
    {
        AiProviderOptions? provider = ResolveProvider(ResolveModel(modelId));
        return provider is not null
            && !string.IsNullOrWhiteSpace(provider.Endpoint)
            && (!string.IsNullOrWhiteSpace(provider.ApiKey) || !string.IsNullOrWhiteSpace(provider.ProtectedApiKey));
    }

    /// <summary>Field-level inheritance: a blank override means "use the platform default".</summary>
    public static string? OrDefault(string? preferred, string? fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;
}

/// <summary>
/// One OpenAI-compatible vendor in the platform catalog. Pointed at any <c>base_url</c>, so the platform
/// runs whichever vendor it likes while tenants address models by product-level id.
/// </summary>
public sealed class AiProviderOptions
{
    /// <summary>Provider kind. Only <c>"openai"</c> is accepted this phase; any other value fails validation.</summary>
    public string Type { get; set; } = AiOptions.OpenAiProviderType;

    /// <summary>OpenAI-compatible base URL. Null or empty means "not configured".</summary>
    public string? Endpoint { get; set; }

    /// <summary>Provider API key in plaintext. Mutually exclusive with <see cref="ProtectedApiKey"/>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Provider API key as ciphertext from <c>IAiSecretProtector</c> — safe to keep in source control or
    /// a config service. Mutually exclusive with <see cref="ApiKey"/>.
    /// </summary>
    public string? ProtectedApiKey { get; set; }
}

/// <summary>
/// One product-level model in the platform catalog. The dictionary key is the stable id a conversation
/// pins; <see cref="Model"/> is the vendor string handed to the provider and is never returned to a client.
/// </summary>
public sealed class AiModelOptions
{
    /// <summary>Provider id this model routes to. Must be a key in <see cref="AiOptions.Providers"/>.</summary>
    public string? Provider { get; set; }

    /// <summary>Vendor model string passed to the provider. Null or empty means the model cannot serve a turn.</summary>
    public string? Model { get; set; }

    /// <summary>Human-facing name shown in the model catalog. Falls back to the catalog id when blank.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Declared capabilities; only <c>"streaming"</c> and <c>"usage"</c> are accepted.</summary>
    public Collection<string> Capabilities { get; set; } = [];

    /// <summary>Per-request provider timeout override. Null inherits <see cref="AiOptions.TimeoutSeconds"/>.</summary>
    public int? TimeoutSeconds { get; set; }
}

/// <summary>
/// A single tenant's override of the platform catalog: which model it defaults to and its system prompt.
/// Tenants bring no endpoint or key this phase — the platform owns every provider.
/// </summary>
public sealed class AiTenantOptions
{
    /// <summary>Tenant default catalog model id. Null inherits <see cref="AiOptions.DefaultModel"/>.</summary>
    public string? DefaultModel { get; set; }

    /// <summary>Tenant-specific system prompt. Null or blank inherits the platform's <see cref="AiOptions.Instructions"/>.</summary>
    public string? Instructions { get; set; }
}

/// <summary>
/// Whether a sandbox backend can do something. Three states on purpose: a vendor that has not
/// documented a capability is not the same as one that has ruled it out, and collapsing the two
/// turns "we do not know" into a silent failure at runtime.
/// </summary>
public enum AiSandboxSupport
{
    /// <summary>The vendor has not said. Consumers must treat this like <see cref="Absent"/> and say so.</summary>
    Unknown = 0,

    /// <summary>The capability exists and is usable.</summary>
    Supported = 1,

    /// <summary>The vendor has ruled it out; behaviour degrades explicitly.</summary>
    Absent = 2,
}

/// <summary>
/// Operator overrides for the capability picture. Every field is nullable so "not set" stays distinct
/// from "set to Unknown"; the resolver falls back to what is known about the backend.
/// </summary>
public sealed class AiSandboxCapabilityOptions
{
    public AiSandboxSupport? Pause { get; set; }

    public AiSandboxSupport? Snapshot { get; set; }

    public AiSandboxSupport? StorageMounts { get; set; }

    public AiSandboxSupport? Persistent { get; set; }

    public AiSandboxSupport? Inventory { get; set; }

    public AiSandboxSupport? Quota { get; set; }

    /// <summary>Account ceiling on concurrent sandboxes. Null means the vendor has not published one.</summary>
    public long? MaxConcurrentInstances { get; set; }

    /// <summary>Longest run a single sandbox accepts. Null means the vendor has not published one.</summary>
    public long? MaxTimeoutSeconds { get; set; }
}

/// <summary>
/// The isolated environment behind the agent's file and script tools.
///
/// The <b>data plane</b> is E2B-shaped across vendors (create / run / kill), so one client serves them
/// all. The <b>control plane</b> is not: each vendor wraps the sandbox in its own product API with its
/// own authentication, so lifecycle is adapted per vendor and only the capabilities below are shared.
///
/// Deployment-level, not per-tenant: the operator supplies one sandbox account and tenant isolation is
/// carried by the workspace prefix and the lease, never by separate credentials.
/// </summary>
public sealed class AiExtensionOptions
{
    /// <summary>Global kill switch for all built-in extension packs.</summary>
    public bool Enabled { get; set; } = true;
}

public sealed class AiSandboxOptions
{
    /// <summary>Tencent Agent Sandbox (E2B-compatible).</summary>
    public const string AgsxBackend = "agsx";

    /// <summary>Aliyun Function Compute sandbox. Optional backend; it cannot pause.</summary>
    public const string FcBackend = "fc";

    /// <summary>Self-hosted CubeSandbox, for on-prem deployments with no outbound access.</summary>
    public const string CubeBackend = "cube";

    public static readonly IReadOnlyList<string> KnownBackends = [AgsxBackend, FcBackend, CubeBackend];

    /// <summary>Which vendor to talk to. Null or empty means no sandbox is configured.</summary>
    public string? Backend { get; set; }

    /// <summary>
    /// The sandbox root domain, exactly as the vendor's own example supplies it
    /// (e.g. <c>ap-guangzhou.tencentags.com</c>). Two hosts hang off it and they are not the same:
    /// the control plane lives at <c>https://api.{Domain}</c> and per-sandbox execution at
    /// <c>https://49983-{sandboxId}.{Domain}</c>. Measured against AGSX — the bare domain does not
    /// resolve at all, so it must never be used as a base URL.
    /// </summary>
    public string? Domain { get; set; }

    /// <summary>
    /// The control-plane base URL. Optional: AGSX derives it as <c>https://api.{Domain}</c>, but
    /// Aliyun requires it explicitly and will not connect otherwise. Set it whenever the vendor
    /// documents one; the derived form is a fallback, never a portability guarantee.
    /// </summary>
    public string? ApiUrl { get; set; }

    /// <summary>Sandbox data-plane API key. Supply through user-secrets or the environment, never appsettings.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Tencent Cloud SecretId for the management plane. A different credential from
    /// <see cref="ApiKey"/>: the data plane takes an E2B-style key, the management plane signs
    /// requests with TC3. Null when the backend has no separate management plane.
    /// </summary>
    public string? SecretId { get; set; }

    /// <summary>TC3 signing secret. Never in appsettings; user-secrets or environment only.</summary>
    public string? SecretKey { get; set; }

    /// <summary>Region the management plane addresses. AGSX runs in ap-guangzhou.</summary>
    public string Region { get; set; } = "ap-guangzhou";

    /// <summary>Default sandbox template id. Templates double as the outbound-network profile.</summary>
    public string? Template { get; set; }

    /// <summary>
    /// Allows operators to create or update sandbox tools with public outbound networking.
    /// Disabled by default because model-generated scripts must not be able to exfiltrate files.
    /// </summary>
    public bool AllowPublicNetwork { get; set; }

    /// <summary>
    /// When true the host refuses to start without a sandbox. The private edition ships this on: an
    /// on-prem deployment sold with file handling must fail at deploy time, not silently lack the tools.
    /// </summary>
    public bool Required { get; set; }

    /// <summary>
    /// How long a sandbox lives without renewal. Renewal and reaping run every minute, so this is
    /// the safety net for a stopped job rather than the normal idle policy.
    /// </summary>
    public int SandboxTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// Ceiling on one command inside the sandbox. A runaway script must not hold a turn open, and the
    /// model's own timeout does not bound this hop.
    /// </summary>
    public int CommandTimeoutSeconds { get; set; } = 120;

    /// <summary>Ceiling on one streamed file transfer between object storage and the sandbox.</summary>
    public int FileTransferTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// The writable directory the tools work in. Measured, not assumed: AGSX's root filesystem is
    /// read-only and <c>mkdir /workspace</c> is denied, while <c>/home/user</c> is writable. A
    /// template or vendor that differs sets this rather than editing the tools.
    /// </summary>
    public string Workspace { get; set; } = "/home/user";

    /// <summary>
    /// How long a lease may sit unused before it is parked — or released, where the backend cannot
    /// pause. Counted from the last tool call, not from the last chat message: a conversation that
    /// is only talking is not using the sandbox and should not be paying for it. Deliberately
    /// shorter than <see cref="SandboxTimeoutSeconds"/> so an idle conversation is parked on purpose
    /// rather than by accident when a safety net happens to expire.
    /// </summary>
    public int IdleGraceSeconds { get; set; } = 60;

    /// <summary>
    /// How long a parked sandbox keeps its workspace. Longer than <see cref="IdleGraceSeconds"/> on
    /// purpose: a paused instance costs no compute, so the trade is a paused slot against a user
    /// coming back to their files. It still has to be finite — where the account publishes no paused
    /// ceiling nothing else bounds a forgotten pause — and paused-slot pressure releases the oldest
    /// parked lease earlier than this.
    /// </summary>
    public int SuspendRetentionSeconds { get; set; } = 300;

    /// <summary>
    /// Capability overrides. Leave unset to take what is known about <see cref="Backend"/>; set a
    /// field when the operator has better information than the defaults.
    /// </summary>
    public AiSandboxCapabilityOptions Capabilities { get; set; } = new();

    /// <summary>True only when all four connection values are present.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Backend)
        && !string.IsNullOrWhiteSpace(Domain)
        && !string.IsNullOrWhiteSpace(ApiKey)
        && !string.IsNullOrWhiteSpace(Template);

    /// <summary>
    /// The control-plane base. <see cref="ApiUrl"/> wins when the vendor supplies one; otherwise the
    /// <c>api.{Domain}</c> form is used. That derivation is AGSX's convention, not a standard — which
    /// is exactly why the explicit value exists.
    /// </summary>
    public string ControlPlaneBase
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ApiUrl))
            {
                return ApiUrl.Trim();
            }

            return string.IsNullOrWhiteSpace(Domain) ? string.Empty : $"https://api.{Domain.Trim()}";
        }
    }

    /// <summary>
    /// Whether the backend can suspend a sandbox and resume it later. True only for an explicit
    /// <see cref="AiSandboxSupport.Supported"/>: an undocumented capability must not be relied on.
    /// </summary>
    public bool SupportsPause => ResolveCapabilities().Pause == AiSandboxSupport.Supported;

    /// <summary>Effective capabilities: operator overrides win, then what is known about the backend.</summary>
    public AiSandboxCapabilities ResolveCapabilities()
    {
        AiSandboxCapabilities known = AiSandboxCapabilities.ForBackend(Backend);
        AiSandboxCapabilityOptions overrides = Capabilities ?? new AiSandboxCapabilityOptions();

        return new AiSandboxCapabilities
        {
            Pause = overrides.Pause ?? known.Pause,
            Snapshot = overrides.Snapshot ?? known.Snapshot,
            StorageMounts = overrides.StorageMounts ?? known.StorageMounts,
            Persistent = overrides.Persistent ?? known.Persistent,
            Inventory = overrides.Inventory ?? known.Inventory,
            Quota = overrides.Quota ?? known.Quota,
            MaxConcurrentInstances = overrides.MaxConcurrentInstances ?? known.MaxConcurrentInstances,
            MaxTimeoutSeconds = overrides.MaxTimeoutSeconds ?? known.MaxTimeoutSeconds,
        };
    }
}