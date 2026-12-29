# Testing

There are three layers, from fastest to most realistic:

| Layer | What | Where | Needs |
|---|---|---|---|
| Unit and API tests | The core: filters, PATCH, schemas, auth, the HTTP API | `tests/ScimBridge.Core.Tests` | Nothing |
| Conformance suite | A connector against what Entra relies on | `ScimBridge.TestKit`, run by each connector's tests | A test instance of the target (none for InMemory) |
| Bruno collection | The running bridge over HTTP, the way Entra calls it | `bruno/` | A running host |

And finally a real Entra tenant with **Provision on demand**; see [connecting-entra.md](connecting-entra.md).

## Run the tests

```bash
dotnet test
```

The repository uses xUnit v3 on Microsoft.Testing.Platform (set in `global.json`). CI (`.github/workflows/ci.yml`) builds, runs the tests and packs on every push to `main` and every pull request, then builds the images.

`tests/ScimBridge.Core.Tests` holds:

| File | Covers |
|---|---|
| `FilterTests.cs` | Parsing and evaluating the filter grammar. |
| `PatchTests.cs` | PATCH paths and operations on a user, including Entra's string booleans, filtered email paths and extension attributes. |
| `SchemaTests.cs` | `Only` and its typo check, telling attribute URNs from schema URNs, and what `/Schemas` serves with and without a declared schema. |
| `ScimApiTests.cs` | The HTTP API end to end through the in-memory connector: auth, Entra's user and group lifecycles, custom extension attributes, paging and projection, error responses, discovery. |
| `WorkloadIdentityFederationTests.cs` | The token endpoint and assertion checks. |
| `InMemoryConformanceTests.cs` | The reference connector running the conformance suite. |
| `InboundTests.cs` | The import into Entra against a stand-in for its endpoint: batches, throttling, retries, failures, the schedule and the settings. |
| `CsvConnectorTests.cs`, `ImporterConformanceTests.cs` | Reading the CSV file, and the import conformance suite. |

On Windows, **Smart App Control** can block freshly built test assemblies from loading, and the test run fails before any test starts. Run the tests in CI, WSL, a dev container or another machine rather than turning that protection off.

## The conformance suite

`ScimBridge.TestKit` has four abstract test classes. A connector's test project subclasses them; the template does this for you in `tests/<Target>.Connector.Tests/ConformanceTests.cs`.

| Class | You implement | It checks |
|---|---|---|
| `UserConnectorConformanceTests` | `CreateUserConnectorAsync()` | Create returns the target's id; get; get unknown returns `null`; query by `userName` finds exactly that user and an unknown one finds nothing; duplicate create throws `Uniqueness`; creating an inactive user; update applies changes and disables and re-enables; an update without changes keeps the user; delete, twice. |
| `GroupConnectorConformanceTests` | `CreateConnectorsAsync()` | Create with members; get unknown returns `null`; query by `displayName`; add and remove members, each twice; replace members; rename; delete, twice. |
| `EntraProvisioningConformanceTests` | `AddConnector(builder, configuration)`, the same call as your `Program.cs` | The connector inside the real core over HTTP, replaying Entra's calls: match, create, duplicate `409`, PATCH with string booleans, disable and re-enable, delete twice; for groups, match with `excludedAttributes=members`, create with members, add, remove and repeat-add, rename, remove by `members[value eq ...]`, delete twice. |

`UserImporterConformanceTests` is for connectors that import into Entra. You implement `CreateUserImporterAsync()`, and it checks that every user has an id and is returned once, says whether it is active, and uses the type `work` for emails and phone numbers. It only reads.

The InMemory version is the shortest example:

```csharp
public class InMemoryUserConformanceTests : UserConnectorConformanceTests
{
    protected override ValueTask<IUserConnector> CreateUserConnectorAsync() =>
        ValueTask.FromResult<IUserConnector>(new InMemoryConnector());
}
```

### Against a real target

- The tests create users named `scimtest.<random>@example.com` and groups named `scimtest-<random>`, and delete them afterwards, so they can run against a shared test instance. If a run is killed, clean up anything with those prefixes.
- Read the target's settings from environment variables, and skip when they are missing, so CI without a test instance stays green. The template does this with `Assert.SkipWhen(...)` on `<Target>__BaseUrl`, and overrides `SkipIfUnavailable()` in the Entra class.
- `EntraProvisioningConformanceTests` also reads environment variables into the host's configuration, and you can add more with the `Configuration` property.

### When the target cannot store something

Override these instead of weakening the tests:

| Property | Class | Set to `false` when |
|---|---|---|
| `StoresExternalId` | `UserConnectorConformanceTests` | The target has no field for Entra's `externalId`. |
| `StoresGroupExternalId` | `GroupConnectorConformanceTests` | The target has no field for a group's `externalId`. |
| `StoresName` | `UserConnectorConformanceTests` | The target does not keep given and family name. |
| `SupportsGroups` | `EntraProvisioningConformanceTests` | The connector has no groups. Also delete the group test class. |

## Bruno

`bruno/` is a [Bruno](https://www.usebruno.com/) collection that calls the bridge the way Entra does, with assertions on every response. Names are unique per run, so it can run again and again against the same host.

1. Start the in-memory host: `dotnet run --project hosts/ScimBridge.Host.InMemory` (`http://localhost:5080`, token `dev-token`).
2. Open the `bruno` folder in Bruno and pick the **InMemory (local)** environment.
3. Run the collection, or send the requests of a folder in order.

From the command line, inside `bruno/`:

```bash
npx @usebruno/cli run --env "InMemory (local)"
```

| Folder | Covers |
|---|---|
| Discovery | `/healthz`, ServiceProviderConfig, ResourceTypes, Schemas, the Enterprise User schema, `401` without a token |
| Users | Entra's match query, create, duplicate `409`, case-insensitive `userName`, `externalId`, PATCH like Entra, re-enable, PUT, paging and `attributes`, delete twice, get after delete |
| Groups | Match without members, create with members, add, remove and repeat-add, rename and remove by filter, user `groups`, PUT members, delete |
| Errors | `invalidFilter`, missing `userName`, malformed JSON with correlation id, `404` |

For the container (`deploy/docker-compose.inmemory.yml`, port 8090), pick **InMemory (docker)** and set its `token` secret to your `SCIM_TOKEN`.

To run the collection against a connector's own host, copy an environment and change `host` and `token`. Point it at a test instance of the target only: it creates and deletes users and groups.

For quick manual calls, `hosts/ScimBridge.Host.InMemory/requests.http` does the same from Visual Studio, Rider or VS Code's REST Client.

## With Entra

The last check before production is a real provisioning run:

1. Run the bridge somewhere Entra can reach over HTTPS (the in-memory compose file is enough for a first try).
2. Connect a test enterprise app as in [connecting-entra.md](connecting-entra.md).
3. Use **Provision on demand** for one user and one group, and compare Entra's steps with the bridge logs (same correlation id).
4. Then assign a few users and turn provisioning on.
