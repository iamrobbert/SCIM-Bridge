using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ScimBridge.Core.Model;

namespace ScimBridge.Core.Hosting;

internal static class ScimResults
{
    public static IResult Json(JsonNode body, int status = StatusCodes.Status200OK, string? location = null) =>
        new ScimJsonResult(body, status, location);

    private sealed class ScimJsonResult(JsonNode body, int status, string? location) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = status;
            httpContext.Response.ContentType = ScimSchemas.ContentType;
            if (location is not null) httpContext.Response.Headers.Location = location;
            await httpContext.Response.WriteAsync(body.ToJsonString(ScimJson.Options));
        }
    }
}
