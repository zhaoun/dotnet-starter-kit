namespace FSH.Modules.Ai.Services.Sandboxes;

/// <summary>
/// A sandbox the vendor handed us. Deliberately ours rather than a vendor SDK type: the data plane
/// is E2B-shaped but not E2B-compatible in detail, and the differences live in exactly the fields
/// this record carries.
/// </summary>
public sealed record AiSandbox(
    string SandboxId,
    string? Domain,
    string? EnvdAccessToken,
    string EnvdVersion,
    string? Alias);

/// <summary>What one command in a sandbox did.</summary>
public sealed record AiCommandResult(int ExitCode, string Stdout, string Stderr);

/// <summary>A sandbox file stream valid only during the download callback.</summary>
public sealed record AiSandboxFileContent(Stream Content, long? ContentLength, string? ContentType);