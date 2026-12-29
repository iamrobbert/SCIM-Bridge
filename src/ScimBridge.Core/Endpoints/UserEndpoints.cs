using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using ScimBridge.Core.Filtering;
using ScimBridge.Core.Hosting;
using ScimBridge.Core.Model;
using ScimBridge.Core.Patching;

namespace ScimBridge.Core.Endpoints;

internal static class UserEndpoints
{
    public static void Map(IEndpointRouteBuilder group)
    {
        group.MapGet("/Users", List);
        group.MapGet("/Users/{id}", Get);
        group.MapPost("/Users", Create);
        group.MapPut("/Users/{id}", Replace);
        group.MapPatch("/Users/{id}", Patch);
        group.MapDelete("/Users/{id}", Delete);
    }

    private static async Task<IResult> List(HttpContext http, IUserConnector connector, IOptions<ScimBridgeOptions> options)
    {
        var req = ScimRequest.From(http, options.Value);
        var candidates = await connector.QueryUsersAsync(new ResourceQuery(req.Filter, req.Wants("groups")), http.ScimContext());
        var matches = candidates
            .Select(u => ToJson(u, req.BaseUrl))
            .Where(j => req.Filter is null || FilterEvaluator.Matches(req.Filter, j));
        return ScimResults.Json(ScimJson.ToNode(req.Page(matches, options.Value.MaxResults)));
    }

    private static async Task<IResult> Get(string id, HttpContext http, IUserConnector connector, IOptions<ScimBridgeOptions> options)
    {
        var req = ScimRequest.From(http, options.Value);
        var user = await connector.GetUserAsync(id, http.ScimContext()) ?? throw ScimException.NotFound("User", id);
        return ScimResults.Json(req.Project(ToJson(user, req.BaseUrl)));
    }

    private static async Task<IResult> Create(HttpContext http, IUserConnector connector, IOptions<ScimBridgeOptions> options, CancellationToken ct)
    {
        var req = ScimRequest.From(http, options.Value);
        var user = ScimJson.FromNode<ScimUser>(await ScimRequest.ReadResourceAsync(http.Request, ct));
        user.Id = null;
        user.Groups = null;
        Validate(user);

        var created = await connector.CreateUserAsync(user, http.ScimContext());
        var json = ToJson(created, req.BaseUrl);
        return ScimResults.Json(req.Project(json), StatusCodes.Status201Created, Location(json));
    }

    private static async Task<IResult> Replace(string id, HttpContext http, IUserConnector connector, IOptions<ScimBridgeOptions> options, CancellationToken ct)
    {
        var req = ScimRequest.From(http, options.Value);
        var current = await connector.GetUserAsync(id, http.ScimContext()) ?? throw ScimException.NotFound("User", id);
        var desired = ScimJson.FromNode<ScimUser>(await ScimRequest.ReadResourceAsync(http.Request, ct));
        desired.Id = id;
        desired.Groups = current.Groups;
        Validate(desired);

        var updated = await connector.UpdateUserAsync(id, current, desired, http.ScimContext());
        return ScimResults.Json(req.Project(ToJson(updated, req.BaseUrl)));
    }

    private static async Task<IResult> Patch(string id, HttpContext http, IUserConnector connector, IOptions<ScimBridgeOptions> options, CancellationToken ct)
    {
        var req = ScimRequest.From(http, options.Value);
        var patch = ScimJson.FromNode<PatchRequest>(await ScimRequest.ReadBodyAsync(http.Request, ct));
        var current = await connector.GetUserAsync(id, http.ScimContext()) ?? throw ScimException.NotFound("User", id);

        var json = ScimJson.ToNode(current);
        PatchApplier.Apply(json, patch.Operations);
        var desired = ScimJson.FromNode<ScimUser>(json);
        desired.Id = id;
        Validate(desired);

        var updated = await connector.UpdateUserAsync(id, current, desired, http.ScimContext());
        return ScimResults.Json(req.Project(ToJson(updated, req.BaseUrl)));
    }

    private static async Task<IResult> Delete(string id, HttpContext http, IUserConnector connector)
    {
        await connector.DeleteUserAsync(id, http.ScimContext());
        return Results.NoContent();
    }

    private static void Validate(ScimUser user)
    {
        if (string.IsNullOrWhiteSpace(user.UserName))
        {
            throw ScimException.InvalidValue("userName is required");
        }
    }

    internal static JsonObject ToJson(ScimUser user, string baseUrl)
    {
        user.Password = null; // never returned
        user.Meta ??= new ScimMeta();
        user.Meta.ResourceType = "User";
        user.Meta.Location = $"{baseUrl}/Users/{Uri.EscapeDataString(user.Id ?? "")}";
        if (user.Groups is not null)
        {
            foreach (var g in user.Groups) g.Ref ??= $"{baseUrl}/Groups/{Uri.EscapeDataString(g.Value ?? "")}";
        }
        var schemas = new List<string> { ScimSchemas.User };
        // Every extension the user carries, the enterprise one and custom ones alike.
        schemas.AddRange((user.AdditionalAttributes ?? [])
            .Where(kv => kv.Key.StartsWith("urn:", StringComparison.OrdinalIgnoreCase) && kv.Value.ValueKind == JsonValueKind.Object)
            .Select(kv => kv.Key));
        user.Schemas = schemas;
        return ScimJson.ToNode(user);
    }

    private static string? Location(JsonObject json) => json["meta"]?["location"]?.GetValue<string>();
}
