using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Reads a configured provider's account balance from the vendor (DeepSeek first). Operator-only
/// (<c>Ai.MonitorPlatform</c>); the provider key is used server-side and never returned to the caller.
/// </summary>
public sealed record GetAiProviderBalanceQuery(string ProviderId) : IQuery<AiProviderBalanceDto>;