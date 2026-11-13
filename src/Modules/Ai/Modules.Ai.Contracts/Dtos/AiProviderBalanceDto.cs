namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// A provider account's balance, as reported by the vendor's balance API (DeepSeek first). Balances
/// are kept as the vendor's exact decimal strings — never parsed into a float here — so the client
/// formats them under the reader's culture without precision loss. Carries no endpoint and no key.
/// </summary>
public sealed record AiProviderBalanceDto(
    string ProviderId,
    bool IsAvailable,
    string Currency,
    string TotalBalance,
    string GrantedBalance,
    string ToppedUpBalance,
    DateTimeOffset RetrievedAtUtc);