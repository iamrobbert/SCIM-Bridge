using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ScimBridge.Core.Model;

namespace ScimBridge.Core.Hosting;

/// <summary>
/// Gives every request a correlation id (echoed as X-Correlation-Id and attached to all log lines),
/// logs one line per request, and turns exceptions into SCIM error responses.
/// </summary>
internal sealed class ScimMiddleware(RequestDelegate next, ILogger<ScimMiddleware> logger)
{
    public const string CorrelationHeader = "X-Correlation-Id";

    private static readonly object CorrelationItemKey = new();

    /// <summary>The correlation id this middleware gave the request (the trace identifier if it did not run).</summary>
    public static string CorrelationIdOf(HttpContext context) =>
        context.Items.TryGetValue(CorrelationItemKey, out var id) && id is string s ? s : context.TraceIdentifier;

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[CorrelationHeader].FirstOrDefault()
            ?? context.Request.Headers["client-request-id"].FirstOrDefault()
            ?? Activity.Current?.TraceId.ToString()
            ?? context.TraceIdentifier;
        context.Response.Headers[CorrelationHeader] = correlationId;
        context.Items[CorrelationItemKey] = correlationId;

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });
        var sw = Stopwatch.StartNew();
        try
        {
            await next(context);
        }
        catch (ScimException ex)
        {
            if ((int)ex.Status >= 500)
                logger.LogError(ex, "SCIM error {Status}: {Detail}", (int)ex.Status, ex.Message);
            else
                logger.LogInformation("SCIM error {Status} {ScimType}: {Detail}", (int)ex.Status, ex.ScimType, ex.Message);
            await WriteError(context, ex.Status, ex.Message, ex.ScimType, ex.RetryAfter);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client went away; nothing to send.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error");
            await WriteError(context, HttpStatusCode.InternalServerError, "Internal error. See the bridge logs for correlation id " + correlationId, null, null);
        }
        finally
        {
            logger.LogInformation("{Method} {Path}{Query} -> {Status} in {Elapsed} ms",
                context.Request.Method, context.Request.Path, context.Request.QueryString, context.Response.StatusCode, sw.ElapsedMilliseconds);
        }
    }

    private static async Task WriteError(HttpContext context, HttpStatusCode status, string detail, string? scimType, TimeSpan? retryAfter)
    {
        if (context.Response.HasStarted) return;
        var correlationId = context.Response.Headers[CorrelationHeader];
        context.Response.Clear();
        context.Response.Headers[CorrelationHeader] = correlationId;
        context.Response.StatusCode = (int)status;
        context.Response.ContentType = ScimSchemas.ContentType;
        if (retryAfter is { } ra)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(ra.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.Error),
            ["status"] = ((int)status).ToString(CultureInfo.InvariantCulture),
            ["detail"] = detail,
        };
        if (scimType is not null) body["scimType"] = scimType;
        await context.Response.WriteAsync(body.ToJsonString(ScimJson.Options));
    }
}
