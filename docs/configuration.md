# Configuration reference

The bridge reads standard ASP.NET Core configuration. In a container, use environment variables, with `__` between levels and `__0`, `__1` for list items. The same settings work in `appsettings.json` under `"Scim"`. `deploy/.env.example` has a commented starting point.

All SCIM settings live in the `Scim` section (`ScimBridgeOptions` in `src/ScimBridge.Core/Hosting/ScimBridgeOptions.cs`).

## General

| Variable | Default | |
|---|---|---|
| `Scim__BasePath` | `/scim/v2` | Path the SCIM endpoints are served under. Entra's Tenant URL is `https://<host>` + this. |
| `Scim__MaxResults` | `200` | Largest page the bridge returns, whatever `count` the client asks for. Also reported in `/ServiceProviderConfig`. |

## Authentication

At least one option must be configured, or the bridge refuses to start. Several can be configured at once; a request is accepted if any of them accepts it.

### Shared secret

| Variable | Default | |
|---|---|---|
| `Scim__Auth__BearerTokens__0` | | A shared secret Entra sends as the bearer token (Entra's **Secret Token** field). Generate with `openssl rand -base64 48`. |
| `Scim__Auth__BearerTokens__1`, ... | | More tokens, all accepted. Use a second one to rotate without downtime. |

Tokens are compared in constant time.

### Entra-issued JWT

Entra sends a JWT it signed when the **Secret Token** field is left empty.

| Variable | Default | |
|---|---|---|
| `Scim__Auth__Jwt__Authority` | | `https://sts.windows.net/<tenant-id>/`. Signing keys and issuer come from its OpenID metadata. |
| `Scim__Auth__Jwt__Audiences__0` | | For Entra provisioning: `8adf8e6e-67b2-4cf2-a259-e3dc5476c621`. When no audience is set, the audience is not checked. |
| `Scim__Auth__Jwt__ValidIssuers__0` | | Optional extra issuers to accept besides the authority, for example the v2 issuer `https://login.microsoftonline.com/<tenant-id>/v2.0`. |

### Workload Identity Federation

The bridge serves an OAuth token endpoint; Entra trades a signed assertion for a short-lived bridge token. Full explanation and Entra steps: [entra-workload-identity-federation.md](entra-workload-identity-federation.md).

| Variable | Default | |
|---|---|---|
| `Scim__Auth__WorkloadIdentityFederation__ClientId` | | Required. Any value you choose; paste it into Entra's Client ID. Not a secret. |
| `Scim__Auth__WorkloadIdentityFederation__Issuer` | | Required. `https://login.microsoftonline.com/<tenant-id>/v2.0`, must be https. |
| `Scim__Auth__WorkloadIdentityFederation__Audience` | | Required. Exactly as Entra shows it, e.g. `api://<workload-identity-app-id>`. |
| `Scim__Auth__WorkloadIdentityFederation__AuthorizedParty` | | Required. Entra's Authorized Party (`azp`). |
| `Scim__Auth__WorkloadIdentityFederation__Subject` | | Optional: also require this `sub`. |
| `Scim__Auth__WorkloadIdentityFederation__JwksUri` | from the issuer's metadata | Optional, must be https. |
| `Scim__Auth__WorkloadIdentityFederation__SigningKeys__0` | random per process | Base64, at least 32 bytes (`openssl rand -base64 32`). Signs the bridge's tokens; the first key signs, all validate. **Required with more than one replica.** |
| `Scim__Auth__WorkloadIdentityFederation__TokenPath` | `/oauth2/token` | Must start with `/`. Entra's Token URL is `https://<host>` + this. Not under `BasePath`. |
| `Scim__Auth__WorkloadIdentityFederation__AccessTokenLifetime` | `01:00:00` | Between `00:05:00` and `24:00:00`. |

Setting any of `ClientId`, `Issuer`, `Audience` or `AuthorizedParty` turns the option on, and then all four are required.

### Development only

| Variable | Default | |
|---|---|---|
| `Scim__Auth__AllowAnonymous` | `false` | Serve SCIM with no authentication when nothing else is configured. Never in production. |

## Import into Entra

For connectors that implement `IUserImporter`. These settings live in the `Inbound` section; without `Inbound__Endpoint` (and without a dry run) the import is off. How it works and what to set up in Entra: [inbound-provisioning.md](inbound-provisioning.md).

| Variable | Default | |
|---|---|---|
| `Inbound__Endpoint` | | The Provisioning API Endpoint of the API-driven provisioning app in Entra. Ends in `/bulkUpload`. |
| `Inbound__Schedule` | | Five-field cron, for example `0 */4 * * *`. When empty, imports run only through the `import` command. |
| `Inbound__TimeZone` | `UTC` | Time zone of the schedule, for example `Europe/Amsterdam`. Other zones than UTC need an image with time zone data, such as `aspnet:10.0-noble-chiseled-extra`. |
| `Inbound__DryRun` | `false` | Read and check the users and log the counts, but send nothing. |
| `Inbound__Auth__Method` | | Required, except for a dry run: `ManagedIdentity`, `WorkloadIdentity`, `Certificate` or `ClientSecret`. |
| `Inbound__Auth__TenantId`, `Inbound__Auth__ClientId` | | Required for `Certificate` and `ClientSecret`. With `ManagedIdentity`, `ClientId` selects a user-assigned identity. |
| `Inbound__Auth__CertificatePath` | | For `Certificate`: a PEM file with certificate and private key, or a PFX file without a password. |
| `Inbound__Auth__ClientSecret` | | For `ClientSecret`. |

A connector that only imports serves no SCIM endpoints and needs no `Scim__Auth__*` settings.

## What is checked at startup

The bridge fails fast rather than on Entra's first call:

- no authentication configured (and `AllowAnonymous` not set);
- a Workload Identity Federation setting missing, not https, out of range, or a signing key that is not base64 or shorter than 32 bytes;
- no connector registered, or more than one;
- an `Inbound` setting missing or invalid, including a schedule that never occurs, or `Inbound` set for a connector that cannot import;
- the connector's own options, if it validates them on start (the template's `AddMyTargetClient` checks that `BaseUrl` is an absolute URL).

## Connector settings

Each connector reads its own section, named after the target, for example `Acme__BaseUrl` and `Acme__ApiKey` in a connector made from the template. The connector's README lists them. The in-memory connector has none.

## Hosting settings

These are standard .NET settings that the images and hosts in this repository rely on.

| Variable | Value in this repo | |
|---|---|---|
| `ASPNETCORE_HTTP_PORTS` | `8080` (set in the Dockerfiles) | Port the container listens on. Terminate TLS in front of it. |
| `ASPNETCORE_ENVIRONMENT` | `Production` unless set | `Development` loads `appsettings.Development.json`; for the in-memory host that adds the token `dev-token`. |
| `Logging__LogLevel__Default` | `Information` | `Information` logs one line per request. `Microsoft.AspNetCore` is set to `Warning` to keep the framework quiet. |

Logs are JSON on stdout (`AddJsonConsole` with scopes on), and each line carries the request's `CorrelationId`.

## Local defaults

| Host | URL | Token |
|---|---|---|
| `dotnet run --project hosts/ScimBridge.Host.InMemory` | `http://localhost:5080/scim/v2` | `dev-token` (from `appsettings.Development.json`) |
| `deploy/docker-compose.inmemory.yml` | `http://localhost:8090/scim/v2` | `SCIM_TOKEN` from your shell (required) |
