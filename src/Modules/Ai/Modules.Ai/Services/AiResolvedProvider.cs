namespace FSH.Modules.Ai.Services;

/// <summary>
/// The provider settings a chat client is built from, after tenant overrides have been folded into the
/// platform default. Internal so the resolved values — including the plaintext key — cannot leak
/// through the module's public surface; only <see cref="IAiChatClientFactory"/> hands out a client.
/// </summary>
/// <param name="Endpoint">OpenAI-compatible base URL.</param>
/// <param name="ApiKey">Plaintext provider key, already unprotected if it came from ciphertext.</param>
/// <param name="ChatModel">Chat model id.</param>
/// <param name="TimeoutSeconds">Per-request provider timeout.</param>
/// <param name="MaxIterations">Agent iteration cap, fed to the harness's per-request invocation limit.</param>
/// <param name="EndpointHash">
/// SHA-256 hex of <paramref name="Endpoint"/>. Stored on a conversation so a later resume can prove the
/// provider has not changed underneath a serialized session — a hash, so the URL is not duplicated into
/// the transcript table and the key is never near it.
/// </param>
internal sealed record AiResolvedProvider(
    string Endpoint,
    string ApiKey,
    string ChatModel,
    int TimeoutSeconds,
    int MaxIterations,
    string EndpointHash);
