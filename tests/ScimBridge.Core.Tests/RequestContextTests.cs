using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScimBridge.Connectors.InMemory;

namespace ScimBridge.Core.Tests;

/// <summary>Checks that every connector call gets the request's correlation id, a logger and its abort token.</summary>
public sealed class RequestContextTests : IAsyncLifetime
{
    private const string Token = "test-token";
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Scim:Auth:BearerTokens:0"] = Token });
        builder.Services.AddScimBridge(builder.Configuration).AddConnector<RecordingConnector>(ServiceLifetime.Singleton);
        _app = builder.Build();
        _app.MapScim();
        await _app.StartAsync(TestContext.Current.CancellationToken);
        _client = _app.GetTestClient();
        _client.BaseAddress = new Uri("http://localhost/scim/v2/");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private RecordingConnector Connector => _app.Services.GetRequiredService<RecordingConnector>();

    [Fact]
    public async Task ConnectorGetsEntrasClientRequestId()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"Users/{Guid.NewGuid()}");
        request.Headers.Add("client-request-id", "entra-123");
        var r = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("entra-123", r.Headers.GetValues("X-Correlation-Id").Single());
        var context = Assert.Single(Connector.Contexts);
        Assert.Equal("entra-123", context.CorrelationId);
        Assert.NotNull(context.Logger);
        Assert.True(context.CancellationToken.CanBeCanceled);
    }

    [Fact]
    public async Task OneContextPerRequest_WithTheGeneratedCorrelationId()
    {
        var r = await _client.PutAsync($"Users/{Guid.NewGuid()}",
            new StringContent("""{ "userName": "x@example.com" }""", System.Text.Encoding.UTF8, "application/scim+json"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        var correlationId = r.Headers.GetValues("X-Correlation-Id").Single();
        Assert.False(string.IsNullOrEmpty(correlationId));
        Assert.All(Connector.Contexts, c => Assert.Equal(correlationId, c.CorrelationId));
    }

    /// <summary>The in-memory connector, recording the context of each user call.</summary>
    public sealed class RecordingConnector : IUserConnector
    {
        private readonly InMemoryConnector _inner = new();

        public List<ScimRequestContext> Contexts { get; } = [];

        private T Record<T>(ScimRequestContext context, T result)
        {
            lock (Contexts) Contexts.Add(context);
            return result;
        }

        public Task<ScimUser?> GetUserAsync(string id, ScimRequestContext context) =>
            Record(context, _inner.GetUserAsync(id, context));

        public Task<IReadOnlyList<ScimUser>> QueryUsersAsync(ResourceQuery query, ScimRequestContext context) =>
            Record(context, _inner.QueryUsersAsync(query, context));

        public Task<ScimUser> CreateUserAsync(ScimUser user, ScimRequestContext context) =>
            Record(context, _inner.CreateUserAsync(user, context));

        public Task<ScimUser> UpdateUserAsync(string id, ScimUser current, ScimUser desired, ScimRequestContext context) =>
            Record(context, _inner.UpdateUserAsync(id, current, desired, context));

        public Task DeleteUserAsync(string id, ScimRequestContext context) =>
            Record(context, _inner.DeleteUserAsync(id, context));
    }
}
