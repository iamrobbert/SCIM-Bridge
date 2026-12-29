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

internal static class GroupEndpoints
{
    public static void Map(IEndpointRouteBuilder group)
    {
        group.MapGet("/Groups", List);
        group.MapGet("/Groups/{id}", Get);
        group.MapPost("/Groups", Create);
        group.MapPut("/Groups/{id}", Replace);
        group.MapPatch("/Groups/{id}", Patch);
        group.MapDelete("/Groups/{id}", Delete);
    }

    private static async Task<IResult> List(HttpContext http, IGroupConnector connector, IOptions<ScimBridgeOptions> options)
    {
        var req = ScimRequest.From(http, options.Value);
        var includeMembers = req.Wants("members") || FilterMentionsMembers(req.Filter);
        var candidates = await connector.QueryGroupsAsync(new ResourceQuery(req.Filter, includeMembers), http.ScimContext());
        var matches = candidates
            .Select(g => ToJson(g, req.BaseUrl))
            .Where(j => req.Filter is null || FilterEvaluator.Matches(req.Filter, j));
        return ScimResults.Json(ScimJson.ToNode(req.Page(matches, options.Value.MaxResults)));
    }

    private static async Task<IResult> Get(string id, HttpContext http, IGroupConnector connector, IOptions<ScimBridgeOptions> options)
    {
        var req = ScimRequest.From(http, options.Value);
        var group = await connector.GetGroupAsync(id, req.Wants("members"), http.ScimContext()) ?? throw ScimException.NotFound("Group", id);
        return ScimResults.Json(req.Project(ToJson(group, req.BaseUrl)));
    }

    private static async Task<IResult> Create(HttpContext http, IGroupConnector connector, IOptions<ScimBridgeOptions> options, CancellationToken ct)
    {
        var req = ScimRequest.From(http, options.Value);
        var group = ScimJson.FromNode<ScimGroup>(await ScimRequest.ReadResourceAsync(http.Request, ct));
        group.Id = null;
        Validate(group);

        var created = await connector.CreateGroupAsync(group, http.ScimContext());
        var json = ToJson(created, req.BaseUrl);
        return ScimResults.Json(req.Project(json), StatusCodes.Status201Created, json["meta"]?["location"]?.GetValue<string>());
    }

    private static async Task<IResult> Replace(string id, HttpContext http, IGroupConnector connector, IOptions<ScimBridgeOptions> options, CancellationToken ct)
    {
        var req = ScimRequest.From(http, options.Value);
        var desired = ScimJson.FromNode<ScimGroup>(await ScimRequest.ReadResourceAsync(http.Request, ct));
        Validate(desired);
        var current = await connector.GetGroupAsync(id, includeMembers: false, http.ScimContext()) ?? throw ScimException.NotFound("Group", id);

        var change = new GroupChange
        {
            DisplayName = desired.DisplayName != current.DisplayName ? desired.DisplayName : null,
            ReplaceMembers = (desired.Members ?? []).Select(m => m.Value).OfType<string>().ToList(),
        };
        // PUT replaces the whole group, so a body without externalId clears it, as it does for users.
        if (desired.ExternalId != current.ExternalId) change.ExternalId = desired.ExternalId;
        await connector.UpdateGroupAsync(id, change, http.ScimContext());

        var updated = await connector.GetGroupAsync(id, req.Wants("members"), http.ScimContext()) ?? throw ScimException.NotFound("Group", id);
        return ScimResults.Json(req.Project(ToJson(updated, req.BaseUrl)));
    }

    /// <summary>
    /// Member operations become a membership delta for the connector; everything else is applied
    /// to the group's attributes. The group's members are never loaded for a PATCH.
    /// </summary>
    private static async Task<IResult> Patch(string id, HttpContext http, IGroupConnector connector, CancellationToken ct)
    {
        var patch = ScimJson.FromNode<PatchRequest>(await ScimRequest.ReadBodyAsync(http.Request, ct));
        var current = await connector.GetGroupAsync(id, includeMembers: false, http.ScimContext()) ?? throw ScimException.NotFound("Group", id);

        var change = new GroupChange();
        var attributeOps = new List<PatchOperation>();
        foreach (var op in patch.Operations)
        {
            SplitMemberOperation(op, change, attributeOps);
        }

        if (attributeOps.Count > 0)
        {
            var json = ScimJson.ToNode(current);
            json.Remove("members");
            PatchApplier.Apply(json, attributeOps);
            var desired = ScimJson.FromNode<ScimGroup>(json);
            Validate(desired);
            if (desired.DisplayName != current.DisplayName) change.DisplayName = desired.DisplayName;
            if (desired.ExternalId != current.ExternalId) change.ExternalId = desired.ExternalId;
        }

        if (!change.IsEmpty)
        {
            await connector.UpdateGroupAsync(id, change, http.ScimContext());
        }
        return Results.NoContent();
    }

    private static async Task<IResult> Delete(string id, HttpContext http, IGroupConnector connector)
    {
        await connector.DeleteGroupAsync(id, http.ScimContext());
        return Results.NoContent();
    }

    internal static void SplitMemberOperation(PatchOperation op, GroupChange change, List<PatchOperation> attributeOps)
    {
        var kind = op.Kind;

        if (string.IsNullOrWhiteSpace(op.Path))
        {
            // { op: add|replace, value: { displayName: "x", members: [...] } }
            if (op.Value is JsonObject obj && JsonPath.FindKey(obj, "members") is { } key)
            {
                var rest = (JsonObject)obj.DeepClone();
                var members = rest[key];
                rest.Remove(key);
                ApplyMembers(kind, MemberIds(members), change);
                if (rest.Count > 0) attributeOps.Add(new PatchOperation { Op = op.Op, Value = rest });
                return;
            }
            attributeOps.Add(op);
            return;
        }

        var path = PatchPath.Parse(op.Path);
        if (path.Target.Extension is not null || !path.Target.Attribute.Equals("members", StringComparison.OrdinalIgnoreCase))
        {
            attributeOps.Add(op);
            return;
        }

        if (path.ValueFilter is not null)
        {
            // remove members[value eq "id"]
            if (kind != PatchOpKind.Remove || path.SubAttribute is not null)
                throw ScimException.InvalidPath($"Unsupported members path '{op.Path}'");
            if (!path.ValueFilter.TryGetRequiredEquality("value", out var memberId))
                throw ScimException.InvalidFilter("Only members[value eq \"id\"] is supported");
            ApplyMembers(PatchOpKind.Remove, [memberId], change);
            return;
        }

        if (kind == PatchOpKind.Remove && op.Value is null)
        {
            change.ReplaceMembers = [];
            change.AddMembers.Clear();
            change.RemoveMembers.Clear();
            return;
        }

        ApplyMembers(kind, MemberIds(op.Value), change);
    }

    private static void ApplyMembers(PatchOpKind kind, IReadOnlyCollection<string> ids, GroupChange change)
    {
        switch (kind)
        {
            case PatchOpKind.Replace:
                change.ReplaceMembers = ids.ToList();
                change.AddMembers.Clear();
                change.RemoveMembers.Clear();
                break;
            case PatchOpKind.Add when change.ReplaceMembers is not null:
                change.ReplaceMembers = change.ReplaceMembers.Union(ids).ToList();
                break;
            case PatchOpKind.Remove when change.ReplaceMembers is not null:
                change.ReplaceMembers = change.ReplaceMembers.Except(ids).ToList();
                break;
            case PatchOpKind.Add:
                foreach (var id in ids) { change.AddMembers.Add(id); change.RemoveMembers.Remove(id); }
                break;
            case PatchOpKind.Remove:
                foreach (var id in ids) { change.RemoveMembers.Add(id); change.AddMembers.Remove(id); }
                break;
        }
    }

    private static List<string> MemberIds(JsonNode? value)
    {
        var items = value switch
        {
            JsonArray a => a.ToList(),
            null => [],
            _ => [value],
        };
        var ids = new List<string>();
        foreach (var item in items)
        {
            var v = item is JsonObject o ? JsonPath.Get(o, "value") : item;
            if (v is JsonValue jv && jv.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s)) ids.Add(s);
            else throw ScimException.InvalidValue("Each member needs a value");
        }
        return ids;
    }

    private static bool FilterMentionsMembers(FilterNode? filter) => filter switch
    {
        null => false,
        CompareNode c => c.Path.Is("members") || c.Path.Is("members", "value") || c.Path.Is("members", c.Path.SubAttribute),
        ValuePathNode v => v.Path.Is("members"),
        LogicalNode l => FilterMentionsMembers(l.Left) || FilterMentionsMembers(l.Right),
        NotNode n => FilterMentionsMembers(n.Inner),
        _ => false,
    };

    private static void Validate(ScimGroup group)
    {
        if (string.IsNullOrWhiteSpace(group.DisplayName))
            throw ScimException.InvalidValue("displayName is required");
    }

    internal static JsonObject ToJson(ScimGroup group, string baseUrl)
    {
        group.Meta ??= new ScimMeta();
        group.Meta.ResourceType = "Group";
        group.Meta.Location = $"{baseUrl}/Groups/{Uri.EscapeDataString(group.Id ?? "")}";
        if (group.Members is not null)
        {
            foreach (var m in group.Members)
            {
                m.Type ??= "User";
                m.Ref ??= $"{baseUrl}/{(m.Type == "Group" ? "Groups" : "Users")}/{Uri.EscapeDataString(m.Value ?? "")}";
            }
        }
        group.Schemas = [ScimSchemas.Group];
        return ScimJson.ToNode(group);
    }
}
