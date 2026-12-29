# ScimBridge.Templates

```bash
dotnet new install ScimBridge.Templates
dotnet new scimbridge-connector -n Acme
```

Creates `Acme.Connector` (implement `AcmeConnector`), `Acme.Host` (Program.cs and Dockerfile) and `Acme.Connector.Tests` (the SCIM Bridge conformance suite, run against a test instance of the target).
