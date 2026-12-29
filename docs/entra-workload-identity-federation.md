# Entra Workload Identity Federation

Entra can authenticate to the bridge without a shared secret. With **Workload Identity Federation** selected as the provisioning auth method, Entra's provisioning service signs a short-lived assertion with Entra's own keys and trades it for an access token at the bridge's token endpoint. The bridge returns its own token, valid for an hour, and Entra sends that token as the `Bearer` token on every SCIM call. Nothing long-lived is stored in Entra or the bridge that could leak.

Microsoft's description of the flow: [Workload Identity Federation for SCIM Provisioning](https://github.com/AzureAD/SCIMReferenceCode/blob/master/Workload-Identity-Federation-for-SCIM-Provisioning.md).

```
Entra provisioning                                    SCIM Bridge
  │  POST /oauth2/token                                    │
  │    grant_type=client_credentials                       │
  │    client_id=<Client ID>                               │
  │    client_assertion_type=urn:ietf:params:oauth:        │
  │      client-assertion-type:jwt-bearer                  │  checks the assertion's signature against
  │    client_assertion=<JWT signed by Entra>  ──────────► │  Entra's JWKS, and iss, aud, azp, exp/nbf,
  │                                                        │  and that it has not been used before
  │  ◄──────── { access_token, token_type: Bearer,         │
  │              expires_in: 3600 }                        │
  │  GET /scim/v2/Users  Authorization: Bearer <token> ──► │
```

## What the bridge checks

On the assertion Entra posts to the token endpoint:

- The signature, against Entra's published signing keys. Keys are fetched from the issuer's OpenID configuration (or `JwksUri` if set), cached, and refetched when a token arrives with a key id the bridge has not seen, so Entra's key rotation needs no action. If Entra is unreachable the cached keys keep working.
- `iss` equals `Issuer` exactly (the v2 issuer of your tenant, not just the tenant id).
- `aud` equals `Audience`.
- `azp` equals `AuthorizedParty`, Entra's provisioning client.
- `sub` equals `Subject`, if you set one.
- `exp`, `nbf` and `iat`, with two minutes of clock skew. Only RS256 is accepted; unsigned tokens are refused.
- `uti` (or `jti`) has not been seen before, so a captured assertion cannot be replayed. This check is per replica.
- `client_id`, when sent, equals `ClientId`.

The access tokens the bridge issues are HS256 JWTs signed with `SigningKeys`, with issuer and audience `scim-bridge`. They work only on bridges that share the key. Entra's assertion is never accepted on the SCIM endpoints themselves.

## Configure the bridge

| Variable | Default | |
|---|---|---|
| `Scim__Auth__WorkloadIdentityFederation__ClientId` | | Any value you choose (a GUID is fine). You paste it into Entra's Client ID. It is not a secret. |
| `Scim__Auth__WorkloadIdentityFederation__Issuer` | | From Entra: `https://login.microsoftonline.com/<tenant-id>/v2.0` |
| `Scim__Auth__WorkloadIdentityFederation__Audience` | | From Entra, exactly as shown, for example `api://<workload-identity-app-id>`. |
| `Scim__Auth__WorkloadIdentityFederation__AuthorizedParty` | | From Entra: the Authorized Party (azp). |
| `Scim__Auth__WorkloadIdentityFederation__JwksUri` | from the issuer | Optional. From Entra: `https://login.microsoftonline.com/<tenant-id>/discovery/v2.0/keys`. |
| `Scim__Auth__WorkloadIdentityFederation__Subject` | | Optional. Also require this `sub`. |
| `Scim__Auth__WorkloadIdentityFederation__SigningKeys__0` | random per process | Base64, 32 bytes or more: `openssl rand -base64 32`. Required when you run more than one replica. To rotate, put the new key at `__0` and the old one at `__1`, and remove the old one an hour later. |
| `Scim__Auth__WorkloadIdentityFederation__TokenPath` | `/oauth2/token` | Entra's Token URL is `https://<host>` + this. |
| `Scim__Auth__WorkloadIdentityFederation__AccessTokenLifetime` | `01:00:00` | Between 5 minutes and 24 hours. |

The bridge refuses to start if `ClientId`, `Issuer`, `Audience` or `AuthorizedParty` is missing once any of them is set.

Workload Identity Federation works alongside `Scim__Auth__BearerTokens__*`. Keep the static token while you switch an Entra app over, check that provisioning runs, then remove the static token.

## Configure Entra

You need at least the Application Administrator role.

1. Entra admin centre → Enterprise applications → your SCIM Bridge app → Provisioning → Connectivity.
2. Choose **Workload Identity Federation** as the authentication method, then **Select Workload Identity**. Register a new workload identity or pick an existing one.
3. Entra shows Issuer, JWKS URL, Audience and Authorized Party. Put them in the bridge's `Issuer`, `JwksUri`, `Audience` and `AuthorizedParty` settings, choose a `ClientId`, and redeploy the bridge.
4. Back in Entra, fill in:
   - Client ID: your `ClientId`
   - Token URL: `https://<bridge-host>/oauth2/token`
   - Tenant URL (SCIM endpoint): `https://<bridge-host>/scim/v2`
5. Test Connection, then Save.

The bridge logs `Issued SCIM access token to <client id> for tenant <tenant id>` on every successful exchange, and `Token request rejected: <reason>` when it refuses one, which names the claim that did not match.

## Operating notes

- Put the bridge behind TLS 1.2 or later, as for any SCIM endpoint. Rate-limit `/oauth2/token` at your ingress or gateway if it is reachable from the internet.
- The replay check is in memory on each replica. A replayed assertion would have to reach a different replica within its lifetime and would still need to be one Entra signed for this bridge.
- Microsoft's page names the Entra UI fields only loosely and is not yet on Microsoft Learn; check the labels in your tenant against the steps above.
