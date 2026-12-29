<img src="docs/images/logo.svg" alt="SCIM Bridge logo" width="96" height="96">

# SCIM Bridge

Lets Microsoft Entra ID provision users and groups into applications that have no SCIM endpoint, without the on-premises provisioning agent. Each bridge is a small, stateless container: Entra talks SCIM 2.0 to it, and a connector translates that into the target system's own API.

```
Entra provisioning ──SCIM 2.0──▶ ScimBridge.Core ──IUserConnector / IGroupConnector──▶ connector ──▶ target API
                                 (auth, filters, PATCH,
                                  paging, errors, logging)
```

It also works the other way: a connector can import users from a source, such as an HR system, into Entra on a schedule. See [docs/inbound-provisioning.md](docs/inbound-provisioning.md).

**Documentation:** [docs/](docs/README.md) covers the architecture, connecting Entra, configuration, SCIM support, writing and testing a connector.

## Packages

The SCIM work lives in NuGet packages, so a connector for a new target is a small project of its own:

| Package | For | What it holds |
|---|---|---|
| `ScimBridge.Abstractions` | connector authors | `IUserConnector`, `IGroupConnector`, `ScimUser`/`ScimGroup`, `ScimException`, the parsed filter. No ASP.NET Core dependency. |
| `ScimBridge.Core` | the host | The SCIM server: endpoints, filter grammar, PATCH (with Entra's quirks), paging, errors, auth, logging. `AddScimBridge().AddConnector<T>()` and `MapScim()`. |
| `ScimBridge.TestKit` | connector tests | Conformance tests (xUnit v3) every connector runs: user and group behaviour, plus the full Entra HTTP provisioning cycle through the real core. |
| `ScimBridge.Templates` | starting a connector | `dotnet new scimbridge-connector -n Acme`: connector, container host with Dockerfile, conformance tests. |

A whole host:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMyTargetClient(builder.Configuration);   // the connector's own dependencies
builder.Services.AddScimBridge(builder.Configuration).AddConnector<MyTargetConnector>();
var app = builder.Build();
app.MapScim();
app.Run();
```

### Versions and releases

The packages share one [SemVer](https://semver.org) version, which follows from the [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/) on `main`. Merging the release pull request publishes them to nuget.org. See [CONTRIBUTING.md](CONTRIBUTING.md).

## Layout

| Path | What it is |
|---|---|
| `src/ScimBridge.Abstractions`, `src/ScimBridge.Core`, `src/ScimBridge.TestKit` | The packages above. |
| `templates/ScimBridge.Templates` | The `dotnet new` template. |
| `templates/template-repository` | What the [connector template repository](https://github.com/iamrobbert/SCIM-Bridge.Connector.Template) has on top of that, such as the rename script. |
| `src/ScimBridge.Connectors.InMemory` | Reference connector; passes the conformance suite. Holds state, so not for production. |
| `bruno/` | Bruno collection for the SCIM API: discovery, Users and Groups CRUD, filters, PATCH and errors, with tests. Re-runnable against the in-memory host. |
| `hosts/ScimBridge.Host.InMemory` | A bridge with no real target, for trying Entra provisioning and demos. Dockerfile, compose file and a `requests.http` to click through. One replica only; data is lost on restart. |
| `tests/` | Core tests and the conformance suite against the in-memory connector. |

One image per target system. Connectors are compiled in, not loaded at runtime, which keeps images small, versioned and auditable.

## Writing a connector

Full guide: [docs/writing-a-connector.md](docs/writing-a-connector.md).

Start with `dotnet new scimbridge-connector -n <Target>`, or implement `IUserConnector` (and optionally `IGroupConnector`) yourself. The core does everything SCIM; a connector only maps resources:

- Return the target's own id as the SCIM `id`. That removes any need for a mapping table.
- `Query*Async` returns candidates. The core evaluates the filter exactly and pages afterwards, so narrow where the target can (`filter.TryGetRequiredEquality("userName", out var name)`) and otherwise return everything.
- `UpdateUserAsync` gets the current and desired state; the core has already applied PATCH/PUT.
- Groups get membership as a delta (`AddMembers`, `RemoveMembers`, or `ReplaceMembers`).
- Be idempotent: Entra retries. Deleting something that's gone, adding an existing member or removing a missing one must succeed.
- Throw `ScimException` for expected failures (`Uniqueness`, `NotFound`, `TooManyRequests(retryAfter)`).
- Keep no state. Several replicas serve the same target.
- Prove it with the `ScimBridge.TestKit` conformance tests against a test instance of the target.

### Schemas and attribute mapping

A connector declares in code which SCIM schemas and attributes it supports by implementing `IScimSchemaSource`; `/Schemas` and `/ResourceTypes` serve that. A connector that declares nothing gets the RFC 7643 defaults: core User with the enterprise extension (`urn:ietf:params:scim:schemas:extension:enterprise:2.0:User`), and core Group.

```csharp
public ScimConnectorSchema Schema => ScimConnectorSchema.Default with
{
    User = new ScimResourceSchema(
        ScimStandardSchemas.User.Only("userName", "name.givenName", "name.familyName", "displayName", "active", "emails", "externalId"),
        ScimStandardSchemas.EnterpriseUser.Only("department")),
};
```

The declaration is for discovery only. Entra does not read `/Schemas`, and the core accepts attributes outside it: custom extension attributes an Entra admin adds (`urn:ietf:params:scim:schemas:extension:<name>:2.0:User:<attr>`) arrive in `ScimUser.AdditionalAttributes`, whether Entra sends them nested under the extension URN or flattened, and are filterable and patchable like any other attribute. The connector decides what to store.

The mapping from SCIM attributes to the target's fields is fixed in the connector's code, not configurable. To change what lands in a target field, an admin changes what Entra puts in the SCIM attribute (Provisioning → Attribute mapping in Entra), for example `userPrincipalName` or `mail` into `userName`. So every connector documents its mapping as a table in its own README, laid out as in [docs/connector-mapping-template.md](docs/connector-mapping-template.md).

## Configuration

Every setting: [docs/configuration.md](docs/configuration.md).

Everything is environment variables (`__` separates levels). See `deploy/.env.example`.

| Variable | Default | |
|---|---|---|
| `Scim__BasePath` | `/scim/v2` | Entra's Tenant URL is `https://<host>` + this. |
| `Scim__Auth__BearerTokens__0` | | Shared secret for Entra's Secret Token field. Add `__1` to rotate without downtime. |
| `Scim__Auth__Jwt__Authority` | | Validate Entra JWTs instead: `https://sts.windows.net/<tenant-id>/`. |
| `Scim__Auth__Jwt__Audiences__0` | | For Entra provisioning: `8adf8e6e-67b2-4cf2-a259-e3dc5476c621`. |
| `Scim__Auth__WorkloadIdentityFederation__*` | | Entra's secretless Workload Identity Federation: `ClientId`, `Issuer`, `Audience`, `AuthorizedParty`, `SigningKeys__0`. See [docs/entra-workload-identity-federation.md](docs/entra-workload-identity-federation.md). |
| `Scim__MaxResults` | `200` | Largest page returned. |
| `Inbound__*` | | Import users into Entra: endpoint, schedule and credentials. See [docs/configuration.md](docs/configuration.md#import-into-entra). |

Each connector adds its own settings for reaching the target. The bridge refuses to start without SCIM authentication configured.

## Run

```bash
dotnet test
```

Try it without a target: `dotnet run --project hosts/ScimBridge.Host.InMemory` serves http://localhost:5080/scim/v2 with token `dev-token` (Development only; see `requests.http`). For a full click-through with tests, open the `bruno/` folder in [Bruno](https://www.usebruno.com/), pick the "InMemory (local)" environment and run the collection (or `bru run --env "InMemory (local)"` from `bruno/`). In a container: `SCIM_TOKEN=... docker compose -f deploy/docker-compose.inmemory.yml up --build`, then point an Entra test app at it to watch a real provisioning cycle.

Health check: `GET /healthz` (no auth). Run two or more replicas behind a load balancer (Azure Container Apps, AKS, or anything else); no sticky sessions needed.

## Connect Entra

Step by step, with troubleshooting: [docs/connecting-entra.md](docs/connecting-entra.md).

1. Entra admin centre → Enterprise applications → New application → Create your own → "Integrate any other application you don't find in the gallery".
2. Provisioning → Automatic. Tenant URL `https://<bridge-host>/scim/v2`, Secret Token = your `Scim__Auth__BearerTokens__0`. Test Connection. To avoid a shared secret, choose Workload Identity Federation instead: see [docs/entra-workload-identity-federation.md](docs/entra-workload-identity-federation.md).
3. Mappings: keep `userName` (from `userPrincipalName`) as the matching attribute. Remove mappings the target can't store if you want a quieter log (phone, address, title, manager); the bridge accepts and drops them either way.
4. Assign users and groups, then start provisioning.

Logs are JSON on stdout with a `CorrelationId` per request, also returned as the `X-Correlation-Id` header.

## License

[MIT](LICENSE)
