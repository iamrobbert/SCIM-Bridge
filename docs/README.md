# SCIM Bridge docs

Start with the [project README](../README.md) for what SCIM Bridge is and a quick run.

## Understand it

- [Architecture](architecture.md): how the core, connectors and hosts fit together, what happens on a request, and why each connector is compiled into its own image.
- [SCIM support matrix](scim-support.md): endpoints, filters, paging, PATCH and errors, and how the bridge handles what Entra sends.

## Run it

- [Connecting Entra](connecting-entra.md): set up the enterprise app, authentication, attribute mappings and a first provisioning run.
- [Importing users into Entra](inbound-provisioning.md): the other direction, from an HR system or CSV file into Entra on a schedule.
- [Configuration reference](configuration.md): every `Scim__*` and `Inbound__*` setting, what is checked at startup, and local defaults.
- [Entra Workload Identity Federation](entra-workload-identity-federation.md): secretless authentication from Entra to the bridge.

## Build a connector

- [Writing a connector](writing-a-connector.md): from `dotnet new scimbridge-connector` to a passing conformance suite.
- [Connector mapping page template](connector-mapping-template.md): how every connector documents its attribute mapping.
- [Testing](testing.md): core tests, the TestKit conformance suite, and the Bruno collection.
- [Connector candidates](connector-candidates.md): applications people want to provision from Entra that have no SCIM of their own.

## Terms

| Term | Meaning |
|---|---|
| Connector (target connector) | The code that maps SCIM users and groups to one target system's API. Not to be confused with Entra's own app connectors. |
| Host | The small ASP.NET Core app and container image that runs the core with one connector. |
| Target | The application users are provisioned into. |
| Core | `ScimBridge.Core`, the SCIM 2.0 server every host shares. |
