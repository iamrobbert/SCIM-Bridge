# Connector mapping page template

Every connector documents its attribute mapping the same way, in its own README, so an Entra admin can see what each SCIM attribute does in the target without reading code. The mapping is fixed in the connector's code; this page is its contract. Copy the section below into the connector's README and fill it in.

How to fill it in:

- **One row per SCIM attribute the connector reads**, using the SCIM path as Entra's attribute mapping shows it (`emails[type eq "work"].value`, `urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department`).
- **Target field**: the field or API property in the target, as its own docs name it.
- **On create / On update**: what the connector does. Say so when a field is set on create only, or when the target cannot change it later.
- **When missing**: what happens if Entra sends no value: left as is, cleared, or a default.
- List what Entra commonly sends but the connector ignores, so admins can remove those mappings for a quieter log.
- Keep the table and the connector's `Schema` (`IScimSchemaSource`) in step. If the connector has no `Schema`, say that it advertises the RFC 7643 defaults.

---

## Attribute mapping

<!-- Connector: <Target>, version <x.y.z>. Keep in step with <Target>Connector and its Schema. -->

The mapping is fixed in code. To change what lands in a <Target> field, change what Entra sends in the SCIM attribute: Entra admin centre → Enterprise applications → the app → Provisioning → Attribute mapping.

### Users

| SCIM attribute | <Target> field | On create | On update | When missing | Notes |
|---|---|---|---|---|---|
| `id` | user id | returned by <Target> | never changed | | <Target>'s own id; no mapping table needed |
| `userName` | | required | | rejected (`400`) | Entra's matching attribute. Must be unique; a duplicate returns `409`. Default Entra source: `userPrincipalName`. |
| `externalId` | | | | | Entra's `objectId` by default |
| `active` | | | `false` disables, `true` enables | left as is | |
| `displayName` | | | | | |
| `name.givenName` | | | | | |
| `name.familyName` | | | | | |
| `emails[type eq "work"].value` | | | | | The connector reads `PrimaryEmail`: primary, else work, else first |
| `urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department` | | | | | |

Accepted and ignored: `roles` (roles are not provisioned), `password`, and every attribute not in this table, for example `phoneNumbers`, `addresses`, `title`, `manager`. Remove their mappings in Entra if you want a quieter provisioning log.

### Groups

| SCIM attribute | <Target> field | Notes |
|---|---|---|
| `id` | group id | <Target>'s own id |
| `displayName` | | Entra's matching attribute for groups. Unique? |
| `externalId` | | |
| `members` | | Users only / nested groups? Added and removed as a delta. |

Or: *<Target> has no groups. The bridge serves no `/Groups`; turn off group provisioning in Entra.*

### Discovery

`/Schemas` advertises: <the attributes above> / <the RFC 7643 defaults>.

### Behaviour worth knowing

- What a delete does in <Target>: removed, or deactivated and kept?
- Anything <Target> cannot change after create (for example the login name).
- Rate limits, and how the connector reports them (`429` with `Retry-After`).

---

## Example: InMemory

The reference connector stores every attribute it receives as is, so its table is short.

| SCIM attribute | Stored as | Notes |
|---|---|---|
| `id` | a new GUID | |
| `userName` | as sent | Unique, case-insensitive; a duplicate returns `409` |
| `active` | as sent | Defaults to `true` on create; a PUT without it keeps the current value |
| `password` | not stored | |
| `groups` | computed | From the groups the user is a member of |
| everything else | as sent | Core, Enterprise and custom extension attributes alike |
| Group `displayName` | as sent | Unique, case-insensitive |
| Group `members` | user ids | Adding a user id that does not exist returns `400`; members not in the store are dropped on create |

It has no `Schema`, so `/Schemas` advertises the RFC 7643 defaults.
