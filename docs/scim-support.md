# SCIM support matrix

What the bridge's SCIM 2.0 server (`ScimBridge.Core`) supports, what it does not, and how it handles what Entra sends. This is the same for every connector; whether a target actually stores an attribute is up to its connector and its mapping table.

References: [RFC 7643](https://www.rfc-editor.org/rfc/rfc7643) (schema) and [RFC 7644](https://www.rfc-editor.org/rfc/rfc7644) (protocol).

## Endpoints

All paths are under `Scim:BasePath` (default `/scim/v2`) and need authentication, except where noted.

| Endpoint | Methods | Notes |
|---|---|---|
| `/Users` | `GET`, `POST` | List with filter and paging; create. |
| `/Users/{id}` | `GET`, `PUT`, `PATCH`, `DELETE` | `PUT` and `PATCH` return `200` with the user. `DELETE` returns `204`, also for a user that no longer exists. |
| `/Groups` | `GET`, `POST` | Only if the connector implements `IGroupConnector`; otherwise every `/Groups` request returns `501`. |
| `/Groups/{id}` | `GET`, `PUT`, `PATCH`, `DELETE` | `PUT` returns `200` with the group; `PATCH` and `DELETE` return `204`. |
| `/ServiceProviderConfig` | `GET` | |
| `/ResourceTypes`, `/ResourceTypes/{name}` | `GET` | User, and Group if supported, with the connector's schema extensions. |
| `/Schemas`, `/Schemas/{id}` | `GET` | What the connector declares (`IScimSchemaSource`), else the RFC 7643 defaults. |
| `/healthz` | `GET` | At the root, not under the base path. No authentication. |
| `/oauth2/token` | `POST` | Only with Workload Identity Federation. At the root. No authentication (the assertion is the credential). |

## Features

| Feature | Supported | `ServiceProviderConfig` says |
|---|---|---|
| Filtering | Yes, the full grammar | `filter.supported: true`, `maxResults` = `Scim:MaxResults` |
| PATCH | Yes | `patch.supported: true` |
| Paging (`startIndex`, `count`) | Yes | |
| `attributes`, `excludedAttributes` | Yes | |
| Bulk | No | `bulk.supported: false` |
| Sorting (`sortBy`, `sortOrder`) | No, ignored | `sort.supported: false` |
| ETags / versioning | No | `etag.supported: false` |
| Change password | No | `changePassword.supported: false` |
| `/Me` | No | |
| `POST /.search` | No | |
| Querying across resource types at the root | No | |

Authentication is advertised as `oauthbearertoken`.

## Filters

The core parses the whole RFC 7644 filter grammar and evaluates it itself, after the connector returns candidates. So every filter works with every connector; a connector only narrows the candidates where its API can.

| | Supported |
|---|---|
| Comparison | `eq`, `ne`, `co`, `sw`, `ew`, `gt`, `ge`, `lt`, `le`, `pr` |
| Logical | `and`, `or`, `not (...)`, parentheses |
| Value paths | `emails[type eq "work" and value co "@example.com"]` |
| Sub-attributes | `name.familyName`, `emails.value` |
| Extension attributes | `urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department eq "Sales"` |
| Literals | quoted strings (with `\"`, `\\`, `\n`, `\uXXXX` escapes), `true`, `false`, `null`, numbers |

How comparisons work:

- **Strings** compare case-insensitively, except `id`, `externalId` and `$ref`, which are case-exact as RFC 7643 defines them. So `userName eq "Alice@Example.com"` finds `alice@example.com`.
- **Booleans** match whether the stored value is `true` or the string `"True"`.
- **Numbers** compare numerically; **dates** compare chronologically with `gt`, `ge`, `lt`, `le`.
- **Multi-valued attributes** without a sub-attribute compare their `value`: `emails eq "a@b.c"` matches any email with that value.
- **`pr`** is false for a missing attribute, an empty string and an empty list.
- Keywords and operators are case-insensitive.

An unparsable filter returns `400 invalidFilter`.

## Paging and projection

- `startIndex` is 1-based; values below 1 are treated as 1.
- `count` is capped at `Scim:MaxResults`; without `count`, a page is `MaxResults` long. `count=0` returns only `totalResults`.
- `totalResults` counts every match, not just the page.
- Paging happens in the bridge after filtering. A connector that cannot narrow a query returns every candidate, so a large unnarrowed list is as slow as the target's full listing. Entra's own queries are always narrowed (`userName eq`, `displayName eq`).
- `attributes=a,b` returns only those top-level attributes (an `attributes=name.givenName` keeps all of `name`); `id`, `schemas` and `meta` are always returned.
- `excludedAttributes=a,b.c` removes attributes or sub-attributes, including extension ones.
- On groups, `excludedAttributes=members` (or `attributes` without `members`) tells the connector not to load members at all. On users, leaving out `groups` does the same for group membership.

## Creating (POST)

- `userName` (users) and `displayName` (groups) are required, else `400 invalidValue`.
- A client-supplied `id` is ignored; the connector assigns it. A user's `groups` are ignored (they are read-only).
- Attributes sent flattened as attribute URNs, `"urn:...:extension:acme:2.0:User:costCode": "x"` or `"urn:...:core:2.0:User:displayName": "x"`, are moved into their schema object or to the top level before the connector sees the user. PUT does the same.
- Unknown attributes are kept and passed to the connector in `AdditionalAttributes`.
- `201` with a `Location` header.

## Replacing (PUT)

- **Users**: the body replaces the user; the connector gets the current and the new state. An `active` left out of the body is `null`, which means "not specified", not `false`. `groups` keeps its current value.
- **Groups**: `displayName` and `externalId` are updated if changed; a body without `externalId` clears it, as for users. The body's `members` become the full member list (`ReplaceMembers`). A PUT without `members` empties the group.

## PATCH

The core applies PATCH to the current resource and gives the connector the result (users) or a membership delta (groups). Connectors never see PATCH documents.

| | Supported |
|---|---|
| Operations | `add`, `replace`, `remove`, case-insensitive (`Add`, `Replace` from Entra) |
| Paths | `attr`, `attr.sub`, `attr[filter]`, `attr[filter].sub`, any of them URN-prefixed |
| No path | `add`/`replace` with an object value, including extension objects such as `{ "urn:...:enterprise:2.0:User": { "department": "x" } }` |
| `add` on a multi-valued attribute | Appends; an element whose `value` already exists is not added twice |
| `add`/`replace` on a complex attribute | Merges the given sub-attributes |
| `replace` with a filter that matches nothing | Creates the element from the filter's `eq` conditions: `replace emails[type eq "work"].value` on a user with no work email adds one |
| `remove` of something that is not there | No-op, so retries are harmless |
| `remove` with a value on a multi-valued attribute | Removes the listed elements by `value` |
| `remove` emptying an extension | Removes the extension object |
| `id` | Changing it returns `400 mutability` |
| `meta`, `schemas`, `groups` | Ignored |
| `remove` without a path | `400 noTarget` |
| Unknown `op` | `400 invalidSyntax` |

### Group members

Member operations become a `GroupChange` for the connector; the group's members are never loaded for a PATCH.

| Operation | Becomes |
|---|---|
| `add` `members` with `[{ "value": id }, ...]` | `AddMembers` |
| `remove` `members` with `[{ "value": id }, ...]` | `RemoveMembers` |
| `remove` `members[value eq "id"]` | `RemoveMembers` |
| `replace` `members` with a list | `ReplaceMembers` |
| `remove` `members` without a value | `ReplaceMembers = []` (removes all) |
| No path, value with `members` | As above for the members; other attributes are applied normally |

Several operations in one request combine: an add and a remove of the same id cancel out to the last one. A `members[...]` path is accepted only as `remove members[value eq "id"]`: any other filter returns `400 invalidFilter`, and `add` or `replace` with a filter, or a filtered path with a sub-attribute such as `members[value eq "id"].display`, returns `400 invalidPath`.

## Errors

Errors are RFC 7644 error bodies with `Content-Type: application/scim+json`:

```json
{ "schemas": ["urn:ietf:params:scim:api:messages:2.0:Error"], "status": "409", "scimType": "uniqueness", "detail": "User alice@example.com already exists" }
```

| Status | `scimType` | When |
|---|---|---|
| `400` | `invalidFilter` | The filter does not parse, or a `members[...]` filter other than `value eq`. |
| `400` | `invalidSyntax` | Malformed JSON, a body that is not an object, an unknown PATCH op. |
| `400` | `invalidValue` | `userName` or `displayName` missing, `startIndex`/`count` not an integer, a member without `value`, or the connector rejects a value. |
| `400` | `invalidPath`, `noTarget`, `mutability` | Bad PATCH path, `remove` without path, changing `id`. |
| `401` | | No or invalid token. |
| `404` | | Unknown user, group, schema or resource type. |
| `409` | `uniqueness` | The connector reports a duplicate. |
| `429` | | The connector reports throttling; `Retry-After` is set (30 seconds unless the connector says otherwise). |
| `500` | | An unexpected error. The detail only names the correlation id; the cause is in the bridge log. |
| `501` | | `/Groups` on a connector without groups. |

## Entra's quirks, and what the bridge does

| What Entra sends | What the bridge does |
|---|---|
| Booleans as strings in PATCH: `"value": "False"` | Reads `"True"`/`"False"` as booleans everywhere, also in filters. |
| Capitalised ops: `"op": "Replace"` | Ops are case-insensitive. |
| `replace emails[type eq "work"].value` on a user without a work email | Creates the work email. |
| Path-less PATCH with a whole object, extension objects nested inside | Applies each attribute, extension attributes included. |
| Custom extension attributes flattened as `urn:...:User:attr` keys | Folds them into their extension object on POST and PUT; accepts them as PATCH paths. |
| `GET /Groups?excludedAttributes=members&filter=displayName eq "x"` | Asks the connector for the group without members. |
| Member removal as `remove members` with a value list, or as `members[value eq "id"]` | Both become `RemoveMembers`. |
| Re-adding an existing member, removing a missing one, deleting twice | Succeeds; connectors are required to be idempotent and the TestKit checks it. |
| Test Connection: `userName eq "<random>"` | `200` with `totalResults: 0`. |
| `roles` with `"primary": "True"` | Accepted and passed on; connectors do not provision roles. |
| Attributes the target does not store | Accepted and passed on; the connector ignores what is not in its mapping. |
| `client-request-id` header | Used as the request's correlation id in logs and `X-Correlation-Id`. |

Microsoft's description of its SCIM client: [Tutorial: Develop and plan provisioning for a SCIM endpoint](https://learn.microsoft.com/entra/identity/app-provisioning/use-scim-to-provision-users-and-groups).
