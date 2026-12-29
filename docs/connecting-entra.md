# Connecting Entra

How to point Entra ID's provisioning service at a running bridge. The steps are the same for every connector; only the attribute mapping differs, and each connector documents that in its README.

## Before you start

- **The bridge must be reachable from the internet over HTTPS.** Entra's provisioning service calls it from Microsoft's cloud, not from your network. Put it behind TLS 1.2 or later (a container platform's ingress, an application gateway, or a reverse proxy).
- **Authentication is configured.** The bridge refuses to start without it. Pick one of the options in step 3 and set it before you deploy. See [configuration.md](configuration.md).
- **You have the Application Administrator role** (or Cloud Application Administrator) in Entra.
- **Check the bridge is up**: `GET https://<bridge-host>/healthz` returns `200` without a token.

The in-memory host is fine for a first run: `SCIM_TOKEN=... docker compose -f deploy/docker-compose.inmemory.yml up --build`, exposed through a tunnel or a test deployment.

## 1. Create the enterprise app

Entra admin centre → **Enterprise applications** → **New application** → **Create your own application** → name it (for example "Acme SCIM Bridge") → **Integrate any other application you don't find in the gallery (Non-gallery)** → **Create**.

If users also sign in to the target with Entra, keep provisioning on this app or on the existing SSO app; either works. Assignments drive provisioning on the app where provisioning is configured.

## 2. Turn on provisioning

In the app: **Provisioning** → **Get started** (or **Connectivity**) → Provisioning Mode **Automatic**.

**Tenant URL**: `https://<bridge-host>/scim/v2` (the host plus `Scim__BasePath`).

## 3. Choose how Entra authenticates

| Option | In Entra | In the bridge | When |
|---|---|---|---|
| **Secret token** | Paste the token into **Secret Token**. | `Scim__Auth__BearerTokens__0` | Simplest. Rotate by adding the new token as `__1`, switching Entra, then removing the old one. |
| **Entra-issued JWT** | Leave **Secret Token** empty. Entra then sends a JWT it signed for its provisioning service. | `Scim__Auth__Jwt__Authority=https://sts.windows.net/<tenant-id>/` and `Scim__Auth__Jwt__Audiences__0=8adf8e6e-67b2-4cf2-a259-e3dc5476c621` | No secret to manage. Note that the audience is the same for every Entra provisioning job in the tenant, so this trusts any provisioning app of that tenant. |
| **Workload Identity Federation** | Choose **Workload Identity Federation** as the authentication method. | `Scim__Auth__WorkloadIdentityFederation__*` | No secret, scoped to one workload identity. Full walk-through: [entra-workload-identity-federation.md](entra-workload-identity-federation.md). |

The bridge accepts any configured option, so you can run two at once while switching over.

## 4. Test Connection

Click **Test Connection**. Entra asks for a user with a random `userName` (`GET /Users?filter=userName eq "<random>"`) and expects `200` with no results. The bridge always answers that correctly when the token is right and the connector can reach the target.

If it fails:

| Entra says | Check |
|---|---|
| Unauthorized / 401 | The token in Entra matches `BearerTokens`; for JWT, the tenant id in `Authority`; for WIF, the bridge log line `Token request rejected: <reason>`. |
| Could not connect / timeout | DNS, TLS certificate, ingress rules; `GET /healthz` from outside your network. |
| 500 or 502 | The bridge log for the correlation id. Usually the connector cannot reach the target or its credentials are wrong. |

Then **Save**.

## 5. Attribute mappings

Provisioning → **Mappings** → **Provision Microsoft Entra ID Users** (and **Groups**).

- **Matching attribute**: keep `userName` (from `userPrincipalName` by default) with matching precedence 1. Entra finds existing accounts with `userName eq "x"`, and connectors look that up directly.
- **What goes into `userName`**: change the source here, not in the bridge. If the target's login is the email address, map `mail` to `userName`. The connector's mapping is fixed; this is where you change what it receives.
- **`externalId`** is Entra's `objectId` by default. Keep it.
- **Remove what the target does not store.** The connector's README lists what it reads. Everything else (phone numbers, addresses, `title`, `manager`) is accepted and dropped, so removing it only makes the provisioning log quieter.
- **Roles**: leave the `roles` mapping out. Connectors do not provision app roles.
- **Custom attributes**: add them under **Show advanced options** → **Edit attribute list**, with a name like `urn:ietf:params:scim:schemas:extension:acme:2.0:User:costCode`. The bridge accepts them nested or flattened and passes them to the connector, which uses them only if its mapping says so.
- **Groups**: keep `displayName` as the matching attribute and keep `members` mapped. If the connector has no groups, turn off group provisioning (**Provision Microsoft Entra ID Groups** → Enabled: No).

## 6. Scope and assignments

- **Settings** → **Scope**: **Sync only assigned users and groups** (recommended).
- **Users and groups**: assign the users and groups to provision. Assigning a group provisions its members; with group provisioning on, it also provisions the group itself.
- Optionally add **scoping filters** on the mappings to narrow further.

## 7. Try one user first

**Provision on demand**: pick one user and run it. Entra shows each step (match, create or update) with the request and response. The bridge logs the same requests with Entra's `client-request-id` as the correlation id, so you can find them.

## 8. Start provisioning

Set **Provisioning Status** to **On** and **Save**. The first cycle goes through everyone in scope; later cycles only send changes, on Entra's own schedule. Watch **Provisioning logs** in Entra and the bridge's JSON logs.

## What Entra does, and what the target sees

| In Entra | SCIM call | Effect in the target (depends on the connector) |
|---|---|---|
| User assigned | `GET /Users?filter=userName eq ...`, then `POST /Users` (or `PATCH` if found) | Account created or matched |
| User attribute changed | `PATCH /Users/{id}` | Fields updated |
| User disabled, unassigned or soft-deleted | `PATCH active=False` | Account disabled |
| User re-enabled or reassigned | `PATCH active=True` | Account enabled |
| User permanently deleted | `DELETE /Users/{id}` | Account deleted (or whatever the connector documents) |
| Group assigned | `GET /Groups?excludedAttributes=members&filter=displayName eq ...`, then `POST /Groups` | Group created with members |
| Membership changed | `PATCH /Groups/{id}` with member add/remove | Members added or removed |
| Group renamed | `PATCH /Groups/{id}` replace `displayName` | Group renamed |

Unassigning disables rather than deletes by default. Entra controls this under the app's provisioning settings, not the bridge.

## Troubleshooting

- **Find a request in the bridge logs**: every log line carries `CorrelationId`, which is Entra's `client-request-id` for Entra's calls and is returned as `X-Correlation-Id`.
- **`409` on create**: the `userName` already exists in the target but Entra did not match it. Check that the matching attribute and the value in `userName` agree with the target's login (case does not matter to the bridge's filter, but it may to the target's own lookup).
- **Quarantine**: Entra pauses provisioning after repeated failures. Fix the cause, then **Restart provisioning**.
- **`429`**: the connector passed on the target's throttling with a `Retry-After`. Entra backs off and retries; no action needed unless it persists.
- **What the bridge supports, and how it handles what Entra sends**: [scim-support.md](scim-support.md).
