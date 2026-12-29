# Writing a connector

A connector maps SCIM users and groups onto one target system's API. The core does everything SCIM (auth, filters, PATCH, paging, errors), so a connector is a class with ten methods, a schema declaration and a mapping table. Read [architecture.md](architecture.md) first for how the pieces fit.

## 1. Create the solution

There are two ways to start, and both give you the same files. Use your target's name instead of `Acme`: letters and digits only, because it becomes part of class names and settings.

**On GitHub:** open the [connector template](https://github.com/iamrobbert/SCIM-Bridge.Connector.Template), click **Use this template**, clone your new repository and name the connector:

```bash
dotnet run rename.cs Acme
```

This also removes the template's own license, so add yours. Then commit the result.

**On your computer:**

```bash
dotnet new install ScimBridge.Templates
dotnet new scimbridge-connector -n Acme
```

To try unreleased changes, pack this repository and use the packages from a local folder:

```bash
dotnet pack -c Release -o ./artifacts
dotnet new install ./artifacts/ScimBridge.Templates.*.nupkg
dotnet nuget add source "$(pwd)/artifacts" -n scimbridge-local
dotnet new scimbridge-connector -n Acme
```

The template stamps its own version into the new solution (`ScimBridgeVersion` in `Directory.Build.props`), so the connector references SCIM Bridge packages of the same version as the template.

You get:

| Project | What to do there |
|---|---|
| `src/Acme.Connector` | `AcmeConnector` (implement the methods), `AcmeClient` (the target's API calls), `AcmeOptions` (settings, bound from `Acme__*`), `AddAcmeClient` (registers options and an `HttpClient`). |
| `src/Acme.Host` | `Program.cs` and the Dockerfile. Usually nothing to change. |
| `tests/Acme.Connector.Tests` | The conformance suite against a test instance of the target. |
| `README.md` | Fill in the attribute mapping table. |

The connector project references only `ScimBridge.Abstractions`; the host references `ScimBridge.Core`.

## 2. Implement the users

`IUserConnector` has five methods. `InMemoryConnector` in `src/ScimBridge.Connectors.InMemory` is a complete example.

Every method, here and on `IGroupConnector`, takes a `ScimRequestContext` as its last argument (left out of the tables below):

- `context.CancellationToken` is cancelled when Entra drops the request. Pass it to every call to the target.
- `context.Logger` is an `ILogger` named after the connector type. Inside the bridge each line it writes carries the request's `CorrelationId`, so the connector needs no logger of its own.
- `context.CorrelationId` is Entra's `client-request-id` (or the caller's `X-Correlation-Id`). Send it on to the target if its API takes a request id, so one provisioning step can be followed end to end.

To call a connector outside the bridge (a test, a tool), create one: `new ScimRequestContext(correlationId, logger, cancellationToken)`, all optional, or `ScimRequestContext.None`.


| Method | What Entra needs |
|---|---|
| `GetUserAsync(id)` | The user by the target's id, or `null` if it does not exist (the core turns that into `404`). |
| `QueryUsersAsync(query)` | Candidates for `query.Filter`. Entra always asks `userName eq "x"` first, so look that up directly: `query.Filter.TryGetRequiredEquality("userName", out var userName)`. For any other filter you may return every user; the core filters exactly and pages afterwards. Returning too many is correct, only slower. Returning too few is a bug. |
| `CreateUserAsync(user)` | Create it and return it with the target's id in `Id`. If the `userName` exists, throw `ScimException.Uniqueness(...)` so Entra matches instead of duplicating. |
| `UpdateUserAsync(id, current, desired)` | Bring the user to `desired`. The core already applied PATCH or PUT, and `current` is what the core read just before, so compare the two and send only what changed. `desired.Active == false` means disable; `null` means "not specified", not false. |
| `DeleteUserAsync(id)` | Delete it. A user that is already gone is success. |

Things the `ScimUser` model gives you:

- `PrimaryEmail`: the primary email, else the `work` one, else the first.
- `AdditionalAttributes`: the Enterprise User extension and any custom extension attributes, keyed by schema URN, as `JsonElement`. Entra may send custom attributes nested or flattened; the core has already folded flattened ones into their schema object, so you only read the nested shape:

  ```csharp
  if (user.AdditionalAttributes?.TryGetValue(ScimSchemas.EnterpriseUser, out var ext) == true
      && ext.TryGetProperty("department", out var dept))
  {
      target.Department = dept.GetString();
  }
  ```

- `Password` is write-only and never returned. Most targets that sign in through Entra do not need it.
- `Roles` holds any app roles Entra sends. Connectors do not provision roles; ignore them (see [architecture.md](architecture.md#roles-are-not-provisioned)).
- `Groups` is read-only. Fill it in `Get`/`Query` if the target can tell which groups a user is in; the core ignores it on writes.

## 3. Implement the groups (optional)

Implement `IGroupConnector` only if the target has groups. Without it the bridge serves no `/Groups` (they answer `501`) and leaves Group out of `/ResourceTypes`.

| Method | What Entra needs |
|---|---|
| `GetGroupAsync(id, includeMembers)` | Skip loading members when `includeMembers` is false. Entra asks with `excludedAttributes=members`, and groups can be large. |
| `QueryGroupsAsync(query)` | Entra asks `displayName eq "x"`: narrow with `TryGetRequiredEquality("displayName", ...)`. Load members only if `query.IncludeMembers`. |
| `CreateGroupAsync(group)` | Create it with `group.Members` (ids of users in the target). |
| `UpdateGroupAsync(id, change)` | Apply `DisplayName` if not null, and `ExternalId` if `ExternalIdChanged` (a null `ExternalId` then means clear it). Then either `ReplaceMembers` (the full list) or `AddMembers` / `RemoveMembers` (a delta). Adding an existing member or removing a missing one must succeed. |
| `DeleteGroupAsync(id)` | Delete it. A group that is already gone is success. |

Member ids are the SCIM ids of users, which are the target's own user ids, so no lookup is needed.

## Import users into Entra (optional)

Implement `IUserImporter` to let the bridge read users from the target and send them to Entra on a schedule. A connector can have this next to `IUserConnector`, or on its own. How it runs: [inbound-provisioning.md](inbound-provisioning.md).

```csharp
public async IAsyncEnumerable<ScimUser> ImportUsersAsync(ScimRequestContext context)
{
    await foreach (var employee in _client.ListEmployeesAsync(context.CancellationToken))
        yield return ToScimUser(employee);
}
```

- `Id` is the target's own, stable id. The core sends it to Entra as `externalId` and ignores `ScimUser.ExternalId`.
- Return complete users, each one once. Whether you return everyone or only the users that changed is up to the connector.
- Return leavers with `Active = false`. Users you do not return are left alone.
- Give emails and phone numbers the type `work`; Entra ignores the others.
- Put the manager's id in the target in the enterprise extension's `manager.value`.
- Leave `UserName` empty if the target has no login name.

`UserImporterConformanceTests` in the TestKit checks these rules. `InMemoryConnector` in `src/ScimBridge.Connectors.InMemory` is an example.

## 4. Errors

Throw `ScimException` for anything Entra should see; let other exceptions become `500`. The template's `AcmeClient.ToScimError` maps HTTP statuses for you:

| Situation | Throw | Entra sees |
|---|---|---|
| Duplicate on create or rename | `ScimException.Uniqueness(detail)` | `409`, matches the existing object |
| Target refuses a value | `ScimException.InvalidValue(detail)` | `400 invalidValue` |
| Target is throttling | `ScimException.TooManyRequests(detail, retryAfter)` | `429` with `Retry-After` (30 s if you pass `null`), Entra backs off |
| Target is down or answers unexpectedly | `new ScimException(HttpStatusCode.BadGateway, detail)` | `502`, Entra retries later |

Do not throw for "not found" in `Get*Async` (return `null`) or in `Delete*Async` (succeed).

## 5. Declare the schema

Implement `IScimSchemaSource` to say which attributes the connector stores. Start from the standard schemas and narrow them; `Only` throws on a misspelt attribute name, so typos fail at startup.

```csharp
public ScimConnectorSchema Schema { get; } = ScimConnectorSchema.Default with
{
    User = new ScimResourceSchema(
        ScimStandardSchemas.User.Only("userName", "name.givenName", "name.familyName", "displayName", "active", "emails", "externalId"),
        ScimStandardSchemas.EnterpriseUser.Only("department")),
};
```

- Leave `IScimSchemaSource` off to advertise the full RFC 7643 defaults (core User, Enterprise User extension, core Group). `InMemoryConnector` does this, because it stores everything.
- `Without("name.middleName")` drops attributes instead; `With(...)` adds or replaces them.
- A custom extension: `ScimSchemaDefinition.Extension("urn:ietf:params:scim:schemas:extension:acme:2.0:User", ScimAttributeDefinition.String("costCode"))`, added to the `ScimResourceSchema` after the Enterprise extension.

The declaration is discovery only: Entra does not read `/Schemas`, and the core still accepts and passes on attributes outside it. Keep it in step with the mapping table so that what the bridge advertises is what it stores.

## 6. Document the mapping

The mapping from SCIM attributes to target fields is fixed in code; admins change what Entra sends, not what the connector does with it. So every connector's README has a mapping table. Copy the layout from [connector-mapping-template.md](connector-mapping-template.md) and fill in every row: what the connector reads, which target field it writes, and what happens on update and when the value is missing.

## 7. Settings and the host

The connector's own settings live in their own configuration section (`Acme__BaseUrl`, `Acme__ApiKey`), bound and validated at startup in `AddAcmeClient`. Keep secrets in environment variables or your platform's secret store, never in `appsettings.json`.

`AddConnector<AcmeConnector>()` registers the connector as transient by default, so give it no fields that hold state between calls. Inject what it needs (the typed `HttpClient`, options, a logger) through the constructor.

## 8. Test it

Run the conformance suite in `tests/Acme.Connector.Tests` against a test instance of the target:

```bash
export Acme__BaseUrl=https://test.acme.example
export Acme__ApiKey=...
dotnet test
```

Without `Acme__BaseUrl` the tests are skipped, so CI without a test instance stays green. See [testing.md](testing.md) for what the suite checks and how to adjust it when the target cannot store something.

## Checklist

- [ ] `Id` is the target's own id.
- [ ] `QueryUsersAsync` looks up `userName eq` directly; `QueryGroupsAsync` looks up `displayName eq` directly.
- [ ] Duplicate create throws `Uniqueness`.
- [ ] Deletes, repeated member adds and removes of missing members succeed.
- [ ] `Active = false` disables, `true` re-enables, `null` leaves it alone.
- [ ] No state kept between calls.
- [ ] `context.CancellationToken` goes to every call to the target.
- [ ] Target failures become `ScimException`s, throttling with a `Retry-After`.
- [ ] `Schema` lists exactly what the mapping stores.
- [ ] The README mapping table is filled in.
- [ ] The conformance suite passes against a test instance.
- [ ] The image builds from the template's Dockerfile.
