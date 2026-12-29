using System.Collections.Concurrent;
using System.Text.Json;

namespace ScimBridge.Connectors.InMemory;

/// <summary>
/// A connector that keeps users and groups in memory. It exists to test the core and to show
/// the shape of a connector; it is deliberately not stateless and must not be used in production.
/// It stores every attribute it receives, custom extensions included, and declares no schema of its own
/// (no <see cref="IScimSchemaSource"/>), so discovery serves the RFC 7643 defaults.
/// </summary>
public sealed class InMemoryConnector : IUserConnector, IGroupConnector, IUserImporter
{
    private readonly ConcurrentDictionary<string, ScimUser> _users = new();
    private readonly ConcurrentDictionary<string, (ScimGroup Group, HashSet<string> Members)> _groups = new();
    private readonly Lock _lock = new();

    public Task<ScimUser?> GetUserAsync(string id, ScimRequestContext context) =>
        Task.FromResult(_users.TryGetValue(id, out var u) ? WithGroups(Clone(u)) : null);

    public Task<IReadOnlyList<ScimUser>> QueryUsersAsync(ResourceQuery query, ScimRequestContext context)
    {
        IEnumerable<ScimUser> users = _users.Values;
        if (query.Filter.TryGetRequiredEquality("userName", out var userName))
        {
            users = users.Where(u => u.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase));
        }
        return Task.FromResult<IReadOnlyList<ScimUser>>(users.Select(u => WithGroups(Clone(u))).OrderBy(u => u.UserName).ToList());
    }

    public Task<ScimUser> CreateUserAsync(ScimUser user, ScimRequestContext context)
    {
        lock (_lock)
        {
            if (_users.Values.Any(u => u.UserName.Equals(user.UserName, StringComparison.OrdinalIgnoreCase)))
                throw ScimException.Uniqueness($"User {user.UserName} already exists");
            var stored = Clone(user);
            stored.Id = Guid.NewGuid().ToString();
            stored.Password = null;
            stored.Active ??= true;
            stored.Meta = new ScimMeta { Created = DateTimeOffset.UtcNow, LastModified = DateTimeOffset.UtcNow };
            _users[stored.Id] = stored;
            return Task.FromResult(Clone(stored));
        }
    }

    public Task<ScimUser> UpdateUserAsync(string id, ScimUser current, ScimUser desired, ScimRequestContext context)
    {
        lock (_lock)
        {
            if (!_users.TryGetValue(id, out var existing)) throw ScimException.NotFound("User", id);
            if (_users.Values.Any(u => u.Id != id && u.UserName.Equals(desired.UserName, StringComparison.OrdinalIgnoreCase)))
                throw ScimException.Uniqueness($"User {desired.UserName} already exists");
            var stored = Clone(desired);
            stored.Id = id;
            stored.Password = null;
            stored.Groups = null;
            stored.Active ??= existing.Active;
            stored.Meta = new ScimMeta { Created = existing.Meta?.Created, LastModified = DateTimeOffset.UtcNow };
            _users[id] = stored;
            return Task.FromResult(WithGroups(Clone(stored)));
        }
    }

    public Task DeleteUserAsync(string id, ScimRequestContext context)
    {
        lock (_lock)
        {
            _users.TryRemove(id, out _);
            foreach (var g in _groups.Values) g.Members.Remove(id);
        }
        return Task.CompletedTask;
    }

    public Task<ScimGroup?> GetGroupAsync(string id, bool includeMembers, ScimRequestContext context) =>
        Task.FromResult(_groups.TryGetValue(id, out var g) ? Project(g, includeMembers) : null);

    public Task<IReadOnlyList<ScimGroup>> QueryGroupsAsync(ResourceQuery query, ScimRequestContext context) =>
        Task.FromResult<IReadOnlyList<ScimGroup>>(_groups.Values.Select(g => Project(g, query.IncludeMembers)).OrderBy(g => g.DisplayName).ToList());

    public Task<ScimGroup> CreateGroupAsync(ScimGroup group, ScimRequestContext context)
    {
        lock (_lock)
        {
            if (_groups.Values.Any(g => g.Group.DisplayName.Equals(group.DisplayName, StringComparison.OrdinalIgnoreCase)))
                throw ScimException.Uniqueness($"Group {group.DisplayName} already exists");
            var id = Guid.NewGuid().ToString();
            var members = new HashSet<string>((group.Members ?? []).Select(m => m.Value).OfType<string>().Where(_users.ContainsKey));
            var stored = new ScimGroup { Id = id, DisplayName = group.DisplayName, ExternalId = group.ExternalId };
            _groups[id] = (stored, members);
            return Task.FromResult(Project(_groups[id], includeMembers: true));
        }
    }

    public Task UpdateGroupAsync(string id, GroupChange change, ScimRequestContext context)
    {
        lock (_lock)
        {
            if (!_groups.TryGetValue(id, out var g)) throw ScimException.NotFound("Group", id);
            if (change.DisplayName is not null) g.Group.DisplayName = change.DisplayName;
            if (change.ExternalIdChanged) g.Group.ExternalId = change.ExternalId;
            if (change.ReplaceMembers is not null)
            {
                g.Members.Clear();
                g.Members.UnionWith(change.ReplaceMembers);
            }
            foreach (var m in change.AddMembers)
            {
                if (!_users.ContainsKey(m)) throw ScimException.InvalidValue($"User {m} does not exist");
                g.Members.Add(m);
            }
            g.Members.ExceptWith(change.RemoveMembers);
        }
        return Task.CompletedTask;
    }

    public Task DeleteGroupAsync(string id, ScimRequestContext context)
    {
        _groups.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    /// <summary>Every user, inactive ones included. Shows one connector serving both directions.</summary>
    public async IAsyncEnumerable<ScimUser> ImportUsersAsync(ScimRequestContext context)
    {
        await Task.CompletedTask;
        foreach (var user in _users.Values) yield return Clone(user);
    }

    private ScimGroup Project((ScimGroup Group, HashSet<string> Members) g, bool includeMembers) => new()
    {
        Id = g.Group.Id,
        DisplayName = g.Group.DisplayName,
        ExternalId = g.Group.ExternalId,
        Members = includeMembers
            ? g.Members.Select(m => new ScimReference { Value = m, Display = _users.TryGetValue(m, out var u) ? u.DisplayName : null }).ToList()
            : null,
    };

    private ScimUser WithGroups(ScimUser u)
    {
        u.Groups = _groups.Values.Where(g => g.Members.Contains(u.Id!))
            .Select(g => new ScimReference { Value = g.Group.Id, Display = g.Group.DisplayName, Type = "direct" }).ToList();
        return u;
    }

    private static readonly JsonSerializerOptions CloneOptions = new(JsonSerializerDefaults.Web);

    private static ScimUser Clone(ScimUser u) =>
        JsonSerializer.Deserialize<ScimUser>(JsonSerializer.Serialize(u, CloneOptions), CloneOptions)!;
}
