using System.Net;
using FSH.Framework.Core.Exceptions;

namespace FSH.Modules.Ai.Exceptions;

/// <summary>
/// Thrown when a request needs an AI provider and neither the tenant's override nor the platform
/// default supplies a usable endpoint, key and model.
///
/// 503, not 500: the service is not broken, it has not been given a provider. Callers localize it at
/// the throw site (<c>.Localized&lt;AiResources&gt;("Ai.NotConfigured")</c>) rather than in a
/// constructor, so the resource key stays a literal the architecture tests can verify against the catalog.
/// </summary>
public sealed class AiNotConfiguredException : CustomException
{
    private const string DefaultMessage = "The AI provider is not configured for this tenant.";

    /// <summary>Initializes a new instance with the module's standard message.</summary>
    public AiNotConfiguredException()
        : base(DefaultMessage, (IEnumerable<string>?)null, HttpStatusCode.ServiceUnavailable)
    {
    }

    /// <summary>Initializes a new instance with a caller-supplied message.</summary>
    /// <param name="message">The error message; stays English, because it is the log fallback.</param>
    public AiNotConfiguredException(string message)
        : base(message, (IEnumerable<string>?)null, HttpStatusCode.ServiceUnavailable)
    {
    }

    /// <summary>Initializes a new instance with a caller-supplied message and inner exception.</summary>
    /// <param name="message">The error message; stays English, because it is the log fallback.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public AiNotConfiguredException(string message, Exception innerException)
        : base(message, innerException, (IEnumerable<string>?)null, HttpStatusCode.ServiceUnavailable)
    {
    }
}
