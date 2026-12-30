# Architecture

SCIM Bridge lets Microsoft Entra ID provision users and groups into an application that has no SCIM endpoint of its own. Entra speaks SCIM 2.0 to the bridge; the bridge hands each request to a **connector**, which calls the target application's own API.

In these docs a *connector* (or *target connector*, where it could be confused with Entra's own app connectors) is the code that translates SCIM resources into one target system's API.

```
                 ┌──────────────────────── one container image per target ────────────────────────┐
Entra            │  ScimBridge.Core                                          your connector       │   target
provisioning ───▶│  auth · filters · PATCH · paging · errors · logging ───▶  IUserConnector   ───▶│──▶ API
  (SCIM 2.0)     │  /Users /Groups /Schemas ...                               IGroupConnector     │
                 └────────────────────────────────────────────────────────────────────────────────┘
```

## The pieces

| Piece | Project | Role |
|---|---|---|
| Contract | `src/ScimBridge.Abstractions` | `IUserConnector`, `IGroupConnector`, `IUserImporter`, `IScimSchemaSource`, `ScimUser`, `ScimGroup`, the parsed filter (`FilterNode`), `ScimException`. No ASP.NET Core dependency, so a connector library stays small. |
| SCIM server | `src/ScimBridge.Core` | Endpoints, filter parser and evaluator, PATCH engine, paging and projection, authentication, error responses, correlation ids and request logging. Also the scheduled import into Entra. |
| Conformance tests | `src/ScimBridge.TestKit` | xUnit v3 base classes every connector runs. See [testing.md](testing.md). |
| Template | [SCIM-Bridge.Connector.Template](https://github.com/iamrobbert/SCIM-Bridge.Connector.Template) | Its own repository, to start a connector from: connector, host, tests. |
| Connector | e.g. `src/ScimBridge.Connectors.InMemory` | Implements the contract for one target. The in-memory one is the reference and the example used throughout these docs. |
| Host | e.g. `hosts/ScimBridge.Host.InMemory` | A few lines of `Program.cs` plus a Dockerfile: wires the core to one connector. |

A whole host is this:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMyTargetClient(builder.Configuration);   // the connector's own dependencies
builder.Services.AddScimBridge(builder.Configuration).AddConnector<MyTargetConnector>();
var app = builder.Build();
app.MapScim();
app.Run();
```

`AddScimBridge` reads the `Scim` configuration section and sets up authentication. `AddConnector<T>` registers the connector as `IUserConnector` and, if it also implements `IGroupConnector`, as that too. `MapScim` adds the middleware and maps the endpoints under `Scim:BasePath`.

## What happens on a request

1. **`ScimMiddleware`** picks a correlation id (the caller's `X-Correlation-Id`, else Entra's `client-request-id`, else the trace id), returns it as `X-Correlation-Id`, adds it to every log line's scope, and logs one line per request with method, path, status and duration. It turns a `ScimException` into an RFC 7644 error body and any other exception into a `500` that names the correlation id but not the cause.
2. **Authentication and authorization.** Every SCIM route requires one of the configured schemes: static bearer token, Entra JWT, or the bridge's own Workload Identity Federation token. `/healthz` and the WIF token endpoint are anonymous.
3. **The endpoint** parses the query string (`filter`, `startIndex`, `count`, `attributes`, `excludedAttributes`) and the body, then calls the connector with a `ScimRequestContext` (the correlation id, a logger named after the connector, and the request's abort token):
   - **List**: the connector returns *candidates* for the filter. The core evaluates the filter exactly on them, then pages and projects. A connector only has to narrow the result where its API can, typically a direct lookup for Entra's `userName eq "x"`.
   - **Create**: the core validates (`userName` / `displayName` required), clears `id` and `groups`, folds flattened attribute URNs into their schema objects, and calls `Create*Async`.
   - **PATCH / PUT on a user**: the core reads the current user from the connector, applies the PATCH or PUT itself, and calls `UpdateUserAsync(id, current, desired)`. The connector never parses a PATCH document.
   - **PATCH / PUT on a group**: the core turns member operations into a `GroupChange` delta (`AddMembers`, `RemoveMembers`, or `ReplaceMembers`), plus `DisplayName` and `ExternalId` when they change (`ExternalIdChanged` with a null `ExternalId` clears it), and never loads the members for a PATCH, because groups can be large.
4. The core serializes the result as `application/scim+json` and fills `meta.location`, `$ref` links and `schemas`.

The details of what is accepted are in [scim-support.md](scim-support.md).

## The other direction

A connector that implements `IUserImporter` lets the bridge import users from the target into Entra, on a schedule or with the `import` command. It can do so next to `IUserConnector` or on its own. See [inbound-provisioning.md](inbound-provisioning.md).

## Design decisions

### One connector per host, one image per target

A host registers exactly one connector; a second `AddConnector` call throws at startup. Each target system gets its own container image.

Connectors are compiled into the image, not loaded as plugins at runtime. That keeps:

- **images small and self-contained**: only the one connector and its dependencies are in it;
- **versions explicit**: the image tag says exactly which core and connector are running, and the build fails on an incompatible contract change instead of a plugin failing at load time;
- **the attack surface fixed**: nothing can drop code into a running bridge, and a security review covers one known set of assemblies;
- **dependencies isolated**: two connectors that need different versions of a library never meet.

The cost is one build per target, which the template's Dockerfile makes routine.

### Stateless

The bridge stores nothing. A connector returns the target's own id as the SCIM `id`, so no table maps Entra ids to target ids, and any replica can serve any request. Run two or more replicas behind a load balancer without sticky sessions. The in-memory connector is the one exception: it keeps its data in the process, so it runs as a singleton in a single replica and is for trials and tests only.

With Workload Identity Federation, the replicas need the same signing key (`SigningKeys__0`) so a token one replica issued is accepted by the others. See [entra-workload-identity-federation.md](entra-workload-identity-federation.md).

The import into Entra keeps no state either: it remembers no changes or earlier runs. Every replica runs its own schedule, so set the schedule on one replica only.

### Schemas are declared in code

A connector says which SCIM attributes it supports by implementing `IScimSchemaSource`. The core serves that from `/Schemas` and `/ResourceTypes`. Without it the connector gets the standard RFC 7643 schemas: core User with the Enterprise User extension, and core Group. The declaration is for discovery only: Entra does not read `/Schemas`, and the core accepts attributes outside it.

### Mappings are fixed in code

Which SCIM attribute lands in which target field is decided in the connector's code and is not configurable. To put a different value into a target field, an Entra admin changes what Entra sends in the SCIM attribute (Provisioning → Attribute mapping). Every connector documents its mapping in a table; see [connector-mapping-template.md](connector-mapping-template.md).

### Roles are not provisioned

Entra can send app role assignments in `roles`. The core accepts and passes them on in `ScimUser.Roles`, but connectors do not map them to permissions in the target. Access in the target follows group membership, or is managed in the target itself.

### Idempotent by contract

Entra retries. Deleting something that is gone, adding a member who is already there and removing one who is not must all succeed. A create for a `userName` that exists must fail with `409` (`ScimException.Uniqueness`) so Entra matches the existing account instead of duplicating it. The TestKit checks each of these.
