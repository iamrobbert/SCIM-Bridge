# ScimBridge.Core

A SCIM 2.0 server for ASP.NET Core that Entra ID can provision into. It handles everything SCIM, so a connector only maps resources to the target system:

- `/Users`, `/Groups`, `/ServiceProviderConfig`, and `/ResourceTypes` and `/Schemas` built from what the connector declares (`IScimSchemaSource`), RFC 7643 defaults otherwise
- Custom extension attributes accepted, nested or flattened, and passed to the connector
- The full filter grammar, evaluated exactly after the connector returns candidates
- PATCH, including Entra's quirks (string booleans, `emails[type eq "work"].value`, path-less values, member add/remove)
- Paging, `attributes` / `excludedAttributes`, RFC 7644 error responses, `429` with `Retry-After`
- Bearer-token (shared secret, rotatable), Entra JWT, and Entra Workload Identity Federation (secretless; the bridge serves the token endpoint) authentication
- A correlation id per request in logs and the `X-Correlation-Id` header; `/healthz`

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services
    .AddScimBridge(builder.Configuration)   // reads the "Scim" section
    .AddConnector<MyConnector>();           // IUserConnector, optionally IGroupConnector
var app = builder.Build();
app.MapScim();
app.Run();
```

Configuration: `Scim__BasePath` (default `/scim/v2`), `Scim__Auth__BearerTokens__0`, or `Scim__Auth__Jwt__Authority` with `Scim__Auth__Jwt__Audiences__0`, or `Scim__Auth__WorkloadIdentityFederation__*` (`ClientId`, `Issuer`, `Audience`, `AuthorizedParty`, `SigningKeys__0`; the token endpoint is `POST /oauth2/token`), and `Scim__MaxResults`. The host refuses to start without authentication configured.
