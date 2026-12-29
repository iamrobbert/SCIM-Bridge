using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ScimBridge.Core.Hosting;

internal static class ScimRequestContextExtensions
{
    private static readonly object Key = new();

    /// <summary>
    /// The <see cref="ScimRequestContext"/> handed to the connector for this request: the correlation id the
    /// middleware assigned, a logger named after the connector type, and the request's abort token.
    /// </summary>
    public static ScimRequestContext ScimContext(this HttpContext http)
    {
        if (http.Items.TryGetValue(Key, out var existing) && existing is ScimRequestContext context) return context;

        var connectorType = http.RequestServices.GetService<ScimConnectorRegistration>()?.ConnectorType;
        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(connectorType?.FullName ?? "ScimBridge.Connector");
        context = new ScimRequestContext(ScimMiddleware.CorrelationIdOf(http), logger, http.RequestAborted);
        http.Items[Key] = context;
        return context;
    }
}
