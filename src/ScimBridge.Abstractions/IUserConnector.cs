namespace ScimBridge;

/// <summary>
/// What a target system must implement to receive users. The core handles everything SCIM:
/// auth, filter parsing and evaluation, PATCH, paging, attribute projection and error format.
///
/// Rules for implementers:
/// <list type="bullet">
/// <item>Use the target's own id as <see cref="ScimUser.Id"/>, so no mapping table is needed.</item>
/// <item>Hold no state between calls. Several replicas serve the same target.</item>
/// <item>Throw <see cref="ScimException"/> for expected failures (not found, conflict, throttled).</item>
/// </list>
/// </summary>
public interface IUserConnector
{
    /// <returns>The user, or null if it does not exist.</returns>
    Task<ScimUser?> GetUserAsync(string id, ScimRequestContext context);

    /// <summary>
    /// Returns candidate users for a query. The result may be a superset of the matches:
    /// the core evaluates <see cref="ResourceQuery.Filter"/> exactly and pages afterwards.
    /// Narrow it where the target can (for example a direct lookup for <c>userName eq "x"</c>).
    /// </summary>
    Task<IReadOnlyList<ScimUser>> QueryUsersAsync(ResourceQuery query, ScimRequestContext context);

    /// <summary>Creates the user. Throw <see cref="ScimException.Uniqueness"/> if it already exists.</summary>
    Task<ScimUser> CreateUserAsync(ScimUser user, ScimRequestContext context);

    /// <summary>
    /// Brings the user to <paramref name="desired"/>. The core has already applied PATCH or PUT semantics;
    /// <paramref name="current"/> is the state the core read just before, so the connector can send only changes.
    /// </summary>
    Task<ScimUser> UpdateUserAsync(string id, ScimUser current, ScimUser desired, ScimRequestContext context);

    /// <summary>Deletes the user. Deleting a user that no longer exists must succeed silently.</summary>
    Task DeleteUserAsync(string id, ScimRequestContext context);
}

/// <summary>A list request as the connector sees it.</summary>
public sealed record ResourceQuery(FilterNode? Filter, bool IncludeMembers = true);
