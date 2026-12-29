using Microsoft.Extensions.DependencyInjection;
using ScimBridge;
using ScimBridge.Connectors.InMemory;

// A SCIM Bridge with no real target: users and groups live in this process's memory.
// Use it to try Entra provisioning end to end, demo the bridge, or test a client against it.
// Not for production: data is lost on restart and is not shared between replicas, so run exactly one.
var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true; // carries the CorrelationId on every line
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
});

builder.Services
    .AddScimBridge(builder.Configuration)
    // Singleton, unlike real connectors, because the data lives in the connector instance.
    .AddConnector<InMemoryConnector>(ServiceLifetime.Singleton);

var app = builder.Build();
app.Logger.LogWarning("In-memory connector: data is lost on restart. Run a single replica.");
return await app.RunScimBridgeAsync(args);
