using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ScimBridge;

/// <summary>
/// What every connector call gets besides its arguments: the request's cancellation token, its correlation id
/// and a logger. The core creates one per SCIM request; create your own to call a connector directly (tests, tools).
/// </summary>
public sealed class ScimRequestContext
{
    /// <param name="correlationId">The id to log and forward; a new GUID when omitted.</param>
    /// <param name="logger">Where the connector logs; discards everything when omitted.</param>
    /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
    public ScimRequestContext(string? correlationId = null, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        CorrelationId = string.IsNullOrEmpty(correlationId) ? Guid.NewGuid().ToString() : correlationId;
        Logger = logger ?? NullLogger.Instance;
        CancellationToken = cancellationToken;
    }

    /// <summary>
    /// Entra's <c>client-request-id</c> (or the caller's <c>X-Correlation-Id</c>). The bridge returns it in the
    /// X-Correlation-Id response header and puts it on every log line; send it on to the target's API where it
    /// accepts one, so a single provisioning step can be followed end to end.
    /// </summary>
    public string CorrelationId { get; }

    /// <summary>
    /// A logger for the connector. Inside the bridge every line it writes carries the correlation id
    /// (as the CorrelationId scope), so a connector needs no <c>ILogger&lt;T&gt;</c> of its own.
    /// </summary>
    public ILogger Logger { get; }

    /// <summary>Cancelled when the client aborts the request. Pass it to every outgoing call.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>A context with a fresh correlation id, no logging and no cancellation.</summary>
    public static ScimRequestContext None => new();
}
