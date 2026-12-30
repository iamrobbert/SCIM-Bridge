# ScimBridge.Abstractions

The connector contract for SCIM Bridge. A connector references only this package and implements:

- `IUserConnector`: get, query, create, update and delete users.
- `IGroupConnector` (optional): the same for groups, with membership changes as a delta.
- `IScimSchemaSource` (optional): the SCIM schemas and attributes the connector supports, served from `/Schemas` and `/ResourceTypes`. Without it the connector gets the RFC 7643 defaults (core User, the enterprise User extension, core Group). Build one from `ScimStandardSchemas` with `Only`/`Without`, and add custom extensions with `ScimSchemaDefinition.Extension`.

It also holds the SCIM resource models (`ScimUser`, `ScimGroup`), the parsed filter a query carries (`FilterNode`, with `TryGetRequiredEquality` for direct lookups such as Entra's `userName eq "x"`), and `ScimException` for failures Entra should see (`Uniqueness`, `NotFound`, `TooManyRequests`).

The host references `ScimBridge.Core` and registers the connector:

```csharp
builder.Services.AddScimBridge(builder.Configuration).AddConnector<MyConnector>();
app.MapScim();
```

Check a connector with `ScimBridge.TestKit`, or start one from the [connector template](https://github.com/iamrobbert/SCIM-Bridge.Connector.Template).
