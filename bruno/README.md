# Bruno collection

Tests the SCIM API the way Entra ID's provisioning service calls it, against the in-memory host.

1. `dotnet run --project hosts/ScimBridge.Host.InMemory` (serves http://localhost:5080, token `dev-token`)
2. Open this `bruno` folder in Bruno and select the **InMemory (local)** environment.
3. Run the collection with the Runner, or send requests one by one in order within a folder.

| Folder | Covers |
|---|---|
| Discovery | `/healthz`, ServiceProviderConfig, ResourceTypes, Schemas, 401 without a token |
| Users | Entra's match query, create, duplicate 409, filters on userName and externalId, PATCH with string booleans and filtered email path, PUT, paging and `attributes`, idempotent delete |
| Groups | Match with `excludedAttributes=members`, create with members, add/remove/repeat-add members, rename, remove by `members[value eq ...]`, user `groups`, PUT, delete |
| Errors | invalidFilter, invalidValue, invalidSyntax with correlation id, 404 |

Names are unique per run, so the collection can run repeatedly against the same host. For the container (`deploy/docker-compose.inmemory.yml`, port 8090) use **InMemory (docker)** and set its `token` secret to your `SCIM_TOKEN`.

From the command line: `npx @usebruno/cli run --env "InMemory (local)"` inside this folder.
