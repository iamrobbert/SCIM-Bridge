using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ScimBridge.Connectors.InMemory;
using ScimBridge.Core.Inbound;

namespace ScimBridge.Core.Tests;

/// <summary>Runs imports against a stand-in for Entra's bulkUpload endpoint, on a clock that never really waits.</summary>
public sealed class InboundTests : IAsyncDisposable
{
    private const string Endpoint = "https://graph.microsoft.com/v1.0/servicePrincipals/sp/synchronization/jobs/job/bulkUpload";
    private readonly FakeEntra _entra = new();
    private readonly SkippingClock _clock = new();
    private WebApplication? _app;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplication Build<TConnector>(TConnector connector, Dictionary<string, string?>? extra = null) where TConnector : class
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var config = new Dictionary<string, string?>
        {
            ["Inbound:Endpoint"] = Endpoint,
            ["Inbound:Auth:Method"] = "ManagedIdentity",
        };
        foreach (var (k, v) in extra ?? []) config[k] = v;
        builder.Configuration.AddInMemoryCollection(config);
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddScimBridge(builder.Configuration).AddConnector<TConnector>(ServiceLifetime.Singleton);
        builder.Services.Replace(ServiceDescriptor.Singleton(connector));
        builder.Services.AddSingleton<IInboundTokenSource, FakeTokens>();
        builder.Services.AddHttpClient(InboundClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _entra);
        return _app = builder.Build();
    }

    private Task<InboundResult> Run(IEnumerable<ScimUser> users, Dictionary<string, string?>? extra = null) =>
        Build(new ListImporter(users), extra).Services.GetRequiredService<InboundRunner>().RunAsync(Ct);

    private static ScimUser User(string? id, bool? active = true) => new() { Id = id, Active = active, DisplayName = "User " + id };

    private static IEnumerable<ScimUser> Users(int count) => Enumerable.Range(1, count).Select(i => User($"E{i}"));

    [Fact]
    public async Task SendsUsersInBatchesOfFifty()
    {
        var result = await Run(Users(120));

        Assert.True(result.Succeeded);
        Assert.Equal((120, 3), (result.Users, result.BatchesAccepted));
        Assert.Equal([50, 50, 20], _entra.Requests.Select(r => r["Operations"]!.AsArray().Count));
        Assert.Equal("urn:ietf:params:scim:api:messages:2.0:BulkRequest", (string?)_entra.Requests[0]["schemas"]![0]);
        Assert.Equal("application/scim+json", _entra.ContentType);
        Assert.Equal("Bearer test-token", _entra.Authorization);
        Assert.All(_clock.Waits, w => Assert.Equal(InboundClient.Pace, w));
    }

    [Fact]
    public async Task SendsTheTargetsIdAsExternalIdAndLeavesOutWhatIsNotForEntra()
    {
        var user = User("E1", active: false);
        user.ExternalId = "entra-object-id";
        user.Password = "secret";
        user.Groups = [new ScimReference { Value = "g" }];
        user.Meta = new ScimMeta { ResourceType = "User" };
        user.AdditionalAttributes = new()
        {
            [ScimSchemas.EnterpriseUser] = System.Text.Json.JsonSerializer.SerializeToElement(new { department = "Sales" }),
        };
        var result = await Run([user]);

        Assert.Equal(1, result.Inactive);
        var operation = _entra.Requests.Single()["Operations"]![0]!;
        Assert.Equal("POST", (string?)operation["method"]);
        Assert.Equal("/Users", (string?)operation["path"]);
        var data = operation["data"]!.AsObject();
        Assert.Equal("E1", (string?)data["externalId"]);
        Assert.False((bool)data["active"]!);
        Assert.Equal("Sales", (string?)data[ScimSchemas.EnterpriseUser]!["department"]);
        Assert.Equal([ScimSchemas.User, ScimSchemas.EnterpriseUser], data["schemas"]!.AsArray().Select(s => (string?)s));
        foreach (var name in (string[])["id", "userName", "groups", "meta", "password"]) Assert.False(data.ContainsKey(name), name);
    }

    [Fact]
    public async Task SkipsUsersWithoutIdAndRepeatedUsers()
    {
        var result = await Run([User("E1"), User(null), User(" "), User("e1"), User("E2")]);

        Assert.True(result.Succeeded);
        Assert.Equal((2, 3), (result.Users, result.Skipped));
        Assert.Equal(2, _entra.Requests.Single()["Operations"]!.AsArray().Count);
    }

    [Fact]
    public async Task AnEmptyImportSendsNothing()
    {
        Assert.True((await Run([])).Succeeded);
        Assert.Empty(_entra.Requests);
    }

    [Fact]
    public async Task DryRunSendsNothingAndNeedsNoEndpoint()
    {
        var result = await Run(Users(3), new() { ["Inbound:DryRun"] = "true", ["Inbound:Endpoint"] = null, ["Inbound:Auth:Method"] = null });
        Assert.True(result.Succeeded);
        Assert.Equal(3, result.Users);
        Assert.Empty(_entra.Requests);
    }

    [Fact]
    public async Task WaitsAsLongAsEntraAsksWhenThrottled()
    {
        _entra.Next(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(42));
        Assert.True((await Run(Users(1))).Succeeded);
        Assert.Equal(2, _entra.Requests.Count);
        Assert.Contains(TimeSpan.FromSeconds(42), _clock.Waits);
    }

    [Fact]
    public async Task StopsWhenTheDailyQuotaIsUsedUp()
    {
        _entra.Next(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromHours(6));
        Assert.False((await Run(Users(120))).Succeeded);
        Assert.Single(_entra.Requests);
    }

    [Fact]
    public async Task WaitsFiveMinutesWhenEntrasQueueIsFull()
    {
        _entra.Next(HttpStatusCode.InternalServerError, "The bucket that stores the ingested data is full");
        Assert.True((await Run(Users(1))).Succeeded);
        Assert.Contains(InboundClient.QueueFullDelay, _clock.Waits);
    }

    [Fact]
    public async Task GivesUpAfterRepeatedServerErrors()
    {
        for (var i = 0; i < 10; i++) _entra.Next(HttpStatusCode.ServiceUnavailable);
        Assert.False((await Run(Users(120))).Succeeded);
        Assert.Equal(InboundClient.MaxAttempts, _entra.Requests.Count);
    }

    [Fact]
    public async Task ARejectedBatchFailsTheRunButNotTheOtherBatches()
    {
        _entra.Next(HttpStatusCode.BadRequest);
        var result = await Run(Users(120));
        Assert.False(result.Succeeded);
        Assert.Equal((2, 1), (result.BatchesAccepted, result.BatchesRejected));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task StopsAtOnceWithoutAccess(HttpStatusCode status)
    {
        _entra.Next(status);
        Assert.False((await Run(Users(120))).Succeeded);
        Assert.Single(_entra.Requests);
    }

    [Fact]
    public async Task AFailingConnectorFailsTheRunAndKeepsWhatWasSent()
    {
        var result = await Run(Users(60).Concat(Fail()));
        Assert.False(result.Succeeded);
        Assert.Equal(1, result.BatchesAccepted);

        static IEnumerable<ScimUser> Fail()
        {
            yield return User("last");
            throw new InvalidDataException("broken export");
        }
    }

    [Fact]
    public async Task ImportCommandReturnsAnExitCode()
    {
        _entra.Next(HttpStatusCode.Forbidden);
        var app = Build(new ListImporter(Users(1)));
        Assert.Equal(1, await app.RunImportAsync(Ct));
        Assert.Equal(0, await app.RunImportAsync(Ct));
    }

    [Fact]
    public async Task RunsOnTheScheduleInTheConfiguredTimeZone()
    {
        // The clock starts at 2026-12-27 00:00 UTC, 01:00 in Amsterdam, so 04:00 there is 03:00 UTC.
        var importer = new ListImporter(Users(1)) { StopAfter = 2 };
        var app = Build(importer, new() { ["Inbound:Schedule"] = "0 4 * * *", ["Inbound:TimeZone"] = "Europe/Amsterdam" });
        app.MapScim();
        await app.StartAsync(Ct);
        await importer.Stopped.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(TimeSpan.FromHours(3), _clock.Waits.First(w => w > TimeSpan.FromMinutes(1)));
        Assert.Equal(HttpStatusCode.OK, (await app.GetTestClient().GetAsync("/healthz", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.GetTestClient().GetAsync("/scim/v2/Users", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("Inbound:Endpoint", null, "Inbound__Endpoint")]
    [InlineData("Inbound:Endpoint", "http://graph.microsoft.com/x/bulkUpload", "https")]
    [InlineData("Inbound:Endpoint", "https://graph.microsoft.com/v1.0/users", "bulkUpload")]
    [InlineData("Inbound:Schedule", "every day", "cron")]
    [InlineData("Inbound:Schedule", "0 0 30 2 *", "never occurs")]
    [InlineData("Inbound:TimeZone", "Mars/Olympus", "time zone")]
    [InlineData("Inbound:Auth:Method", null, "Inbound__Auth__Method")]
    [InlineData("Inbound:Auth:Method", "ClientSecret", "Inbound__Auth__TenantId")]
    public void RefusesSettingsThatCannotWork(string key, string? value, string message)
    {
        var config = new Dictionary<string, string?> { ["Inbound:Schedule"] = "0 4 * * *", [key] = value };
        var ex = Assert.Throws<InvalidOperationException>(() => Build(new ListImporter([]), config));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void AnImportOnlyConnectorNeedsASchedule()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build(new ListImporter([])).MapScim());
        Assert.Contains("Inbound__Schedule", ex.Message);
    }

    [Fact]
    public void ScimStillNeedsAuthentication()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build(new InMemoryConnector()).MapScim());
        Assert.Contains("No SCIM authentication configured", ex.Message);
    }

    [Fact]
    public async Task OneConnectorServesBothDirections()
    {
        var connector = new InMemoryConnector();
        var created = await connector.CreateUserAsync(new ScimUser { UserName = "a@example.com", ExternalId = "entra-id" }, ScimRequestContext.None);
        var app = Build(connector, new() { ["Scim:Auth:BearerTokens:0"] = "t" });
        app.MapScim();
        await app.StartAsync(Ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/scim/v2/Users/{created.Id}");
        request.Headers.Authorization = new("Bearer", "t");
        Assert.Equal(HttpStatusCode.OK, (await app.GetTestClient().SendAsync(request, Ct)).StatusCode);

        Assert.Equal(0, await app.RunImportAsync(Ct));
        Assert.Equal(created.Id, (string?)_entra.Requests.Single()["Operations"]![0]!["data"]!["externalId"]);
    }

    private sealed class ListImporter(IEnumerable<ScimUser> users) : IUserImporter
    {
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _runs;

        /// <summary>Block for good in this run, so a schedule on the skipping clock does not spin forever.</summary>
        public int StopAfter { get; init; } = int.MaxValue;
        public Task Stopped => _stopped.Task;

        public async IAsyncEnumerable<ScimUser> ImportUsersAsync(ScimRequestContext context)
        {
            if (++_runs >= StopAfter)
            {
                _stopped.TrySetResult();
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
            }
            foreach (var user in users) yield return user;
        }
    }

    private sealed class FakeTokens : IInboundTokenSource
    {
        public ValueTask<string> GetTokenAsync(CancellationToken ct) => ValueTask.FromResult("test-token");
    }

    /// <summary>Answers 202, or first whatever is queued with <see cref="Next"/>.</summary>
    private sealed class FakeEntra : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body, TimeSpan? RetryAfter)> _next = new();
        public List<JsonObject> Requests { get; } = [];
        public string? ContentType { get; private set; }
        public string? Authorization { get; private set; }

        public void Next(HttpStatusCode status, string body = "", TimeSpan? retryAfter = null) => _next.Enqueue((status, body, retryAfter));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(Endpoint, request.RequestUri!.ToString());
            ContentType = request.Content!.Headers.ContentType!.MediaType;
            Authorization = request.Headers.Authorization!.ToString();
            Requests.Add(JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!.AsObject());
            if (!_next.TryDequeue(out var next)) return new HttpResponseMessage(HttpStatusCode.Accepted);
            var response = new HttpResponseMessage(next.Status) { Content = new StringContent(next.Body) };
            if (next.RetryAfter is { } wait) response.Headers.RetryAfter = new(wait);
            return response;
        }
    }

    /// <summary>A clock that jumps ahead instead of waiting, and remembers each wait.</summary>
    private sealed class SkippingClock : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<TimeSpan> _waits = [];
        private DateTimeOffset _now = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

        public IReadOnlyList<TimeSpan> Waits { get { lock (_lock) return [.. _waits]; } }

        public override DateTimeOffset GetUtcNow() { lock (_lock) return _now; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                lock (_lock)
                {
                    _waits.Add(dueTime);
                    _now += dueTime;
                }
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            return new DoneTimer();
        }

        private sealed class DoneTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
