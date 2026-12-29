namespace ScimBridge;

/// <summary>
/// What a target system must implement to receive groups. Optional: a host without one
/// serves no /Groups endpoint and says so in ServiceProviderConfig.
/// </summary>
public interface IGroupConnector
{
    /// <param name="id">The group's id in the target system.</param>
    /// <param name="includeMembers">False when Entra asked with excludedAttributes=members, so skip loading them.</param>
    /// <param name="context">The request's cancellation token, correlation id and logger.</param>
    Task<ScimGroup?> GetGroupAsync(string id, bool includeMembers, ScimRequestContext context);

    /// <summary>Candidate groups; the core filters exactly and pages. See <see cref="IUserConnector.QueryUsersAsync"/>.</summary>
    Task<IReadOnlyList<ScimGroup>> QueryGroupsAsync(ResourceQuery query, ScimRequestContext context);

    /// <summary>Creates the group including its initial members.</summary>
    Task<ScimGroup> CreateGroupAsync(ScimGroup group, ScimRequestContext context);

    /// <summary>
    /// Applies a change. Membership arrives as a delta because Entra sends add/remove member operations
    /// and groups can be large; adding an existing member or removing a missing one must succeed.
    /// </summary>
    Task UpdateGroupAsync(string id, GroupChange change, ScimRequestContext context);

    /// <summary>Deletes the group. Deleting a group that no longer exists must succeed silently.</summary>
    Task DeleteGroupAsync(string id, ScimRequestContext context);
}

public sealed class GroupChange
{
    /// <summary>New display name, or null if unchanged.</summary>
    public string? DisplayName { get; set; }

    private string? _externalId;

    /// <summary>
    /// The new externalId; only meaningful when <see cref="ExternalIdChanged"/> is true. Setting it marks the
    /// externalId as changed, so setting it to null clears the group's externalId.
    /// </summary>
    public string? ExternalId
    {
        get => _externalId;
        set
        {
            _externalId = value;
            ExternalIdChanged = true;
        }
    }

    /// <summary>True when the externalId changes: to <see cref="ExternalId"/>, or cleared when that is null.</summary>
    public bool ExternalIdChanged { get; private set; }

    /// <summary>When set, the full member list replaces the current one (PUT, or PATCH replace on members).</summary>
    public IReadOnlyCollection<string>? ReplaceMembers { get; set; }

    public ISet<string> AddMembers { get; } = new HashSet<string>(StringComparer.Ordinal);

    public ISet<string> RemoveMembers { get; } = new HashSet<string>(StringComparer.Ordinal);

    public bool IsEmpty =>
        DisplayName is null && !ExternalIdChanged && ReplaceMembers is null && AddMembers.Count == 0 && RemoveMembers.Count == 0;
}
