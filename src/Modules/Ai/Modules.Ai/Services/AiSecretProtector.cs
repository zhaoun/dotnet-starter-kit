using Microsoft.AspNetCore.DataProtection;

namespace FSH.Modules.Ai.Services;

/// <summary>
/// Encrypts/decrypts a tenant's AI provider key at rest. The key has to be handed to the provider on
/// every call, so it must be recoverable — a one-way hash would make the module useless. It is
/// therefore protected with ASP.NET Data Protection (key ring persisted to Redis in production) rather
/// than hashed, exactly as <c>WebhookSecretProtector</c> protects a signing secret.
/// </summary>
public interface IAiSecretProtector
{
    string? Protect(string? plaintext);
    string? Unprotect(string? ciphertext);
}

public sealed class AiSecretProtector : IAiSecretProtector
{
    private readonly IDataProtector _protector;

    public AiSecretProtector(IDataProtectionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _protector = provider.CreateProtector("FSH.Ai.TenantApiKey.v1");
    }

    public string? Protect(string? plaintext) =>
        string.IsNullOrEmpty(plaintext) ? null : _protector.Protect(plaintext);

    public string? Unprotect(string? ciphertext) =>
        string.IsNullOrEmpty(ciphertext) ? null : _protector.Unprotect(ciphertext);
}
