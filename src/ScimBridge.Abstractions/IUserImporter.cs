namespace ScimBridge;

/// <summary>
/// What a connector implements to let the bridge import users from the target into Entra (Entra's API-driven
/// inbound provisioning). The core calls it on a schedule, sends the users to Entra in bulk requests and handles
/// batching, throttling and retries. Implement it next to <see cref="IUserConnector"/>, or on its own.
///
/// Rules for implementers:
/// <list type="bullet">
/// <item>Set <see cref="ScimUser.Id"/> to the target's own, stable id. The core sends it to Entra as
/// <c>externalId</c>, which Entra matches (by default on <c>employeeId</c>), and ignores <see cref="ScimUser.ExternalId"/>.</item>
/// <item>Return complete users, never only the attributes that changed. Return each user once.</item>
/// <item>Return leavers with <see cref="ScimUser.Active"/> set to false. Users that are not returned are left alone,
/// so returning everyone and returning only the users that changed are both fine.</item>
/// <item>Give email addresses and phone numbers the type <c>work</c>. Entra ignores the others.</item>
/// <item>Put the manager's id in the target in the enterprise extension's <c>manager.value</c>.</item>
/// <item>Leave <see cref="ScimUser.UserName"/> empty if the target has no login name.</item>
/// </list>
/// </summary>
public interface IUserImporter
{
    /// <summary>
    /// Reads the users to send to Entra. An exception ends the run as failed; users already sent stay sent.
    /// The context's correlation id is the same for the whole run.
    /// </summary>
    IAsyncEnumerable<ScimUser> ImportUsersAsync(ScimRequestContext context);
}
