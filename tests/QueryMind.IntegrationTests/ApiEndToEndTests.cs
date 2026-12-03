using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;

namespace QueryMind.IntegrationTests;

/// <summary>Full stack: HTTP API + background jobs + SignalR + SQLite history against real PostgreSQL with HypoPG.</summary>
[Collection(PostgresCollection.Name)]
public sealed class ApiEndToEndTests : IAsyncLifetime
{
    private const string ApiKey = "integration-test-api-key-00000001";

    private static readonly object[] Workload =
    [
        new { id = "by-customer", sql = "SELECT id, total FROM orders WHERE customer_id = 4242", frequency = 500.0 },
        new { id = "recent-paid", sql = "SELECT id, total FROM orders WHERE status = 'paid' ORDER BY created_at DESC LIMIT 20", frequency = 50.0 },
    ];

    private readonly PostgresFixture _db;
    private WebApplicationFactory<Program>? _factory;

    public ApiEndToEndTests(PostgresFixture db)
    {
        _db = db;
    }

    public Task InitializeAsync()
    {
        if (_db.IsAvailable)
        {
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("QueryMind:Database:TargetConnectionString", _db.TargetConnectionString);
                builder.UseSetting("QueryMind:Database:ShadowConnectionString", _db.ShadowConnectionString);
                builder.UseSetting("QueryMind:Database:HistoryDatabasePath", Path.Combine(Path.GetTempPath(), $"qm-e2e-{Guid.NewGuid():N}.db"));
                builder.UseSetting("QueryMind:Security:ApiKeys:0:Name", "e2e");
                builder.UseSetting("QueryMind:Security:ApiKeys:0:Key", ApiKey);
                builder.UseSetting("QueryMind:Security:Jwt:SigningKey", "integration-test-signing-key-0000000000000001");
                builder.UseSetting("QueryMind:Ai:Provider", "RuleBased");
            });
        }

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    [SkippableFact]
    public async Task Shadow_benchmark_streams_progress_over_signalr_and_persists_the_report()
    {
        _db.SkipIfUnavailable();
        using HttpClient client = CreateClient();
        var events = new ConcurrentQueue<(string Name, JsonElement Snapshot)>();
        var finished = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HubConnection hub = CreateHub();
        hub.On<JsonElement>("benchmark.progress", s => events.Enqueue(("benchmark.progress", s)));
        hub.On<JsonElement>("job.completed", s =>
        {
            events.Enqueue(("job.completed", s));
            finished.TrySetResult(s);
        });
        hub.On<JsonElement>("job.failed", s => finished.TrySetResult(s));
        await hub.StartAsync();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/v1/benchmarks", UriKind.Relative),
            new { queries = Workload, storageBudgetMegabytes = 256.0, iterations = 3, warmupIterations = 1 });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument accepted = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Guid jobId = accepted.RootElement.GetProperty("id").GetGuid();
        JsonElement? snapshot = await hub.InvokeAsync<JsonElement?>("Subscribe", jobId);
        Assert.NotNull(snapshot);

        JsonElement done = await finished.Task.WaitAsync(TimeSpan.FromMinutes(2));
        Assert.Equal("Succeeded", done.GetProperty("state").GetString());
        Assert.Equal(100, done.GetProperty("percent").GetDouble());

        List<double> percents = events.Where(e => e.Name == "benchmark.progress").Select(e => e.Snapshot.GetProperty("percent").GetDouble()).ToList();
        Assert.NotEmpty(percents);
        Assert.Equal(percents.OrderBy(p => p), percents);
        Assert.Contains(events, e => e.Name == "benchmark.progress" && e.Snapshot.GetProperty("stage").GetString() == "build-indexes");
        // The single job streams the whole pipeline: advisor (0–20%), HypoPG what-if (20–40%), shadow benchmark (40–100%).
        Assert.Contains(events, e => e.Name == "benchmark.progress" && e.Snapshot.GetProperty("stage").GetString() == "select");
        Assert.Contains(events, e => e.Name == "benchmark.progress" && e.Snapshot.GetProperty("stage").GetString() == "what-if");

        using HttpResponseMessage reportResponse = await client.GetAsync(new Uri($"/api/v1/reports/{jobId}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, reportResponse.StatusCode);
        using JsonDocument stored = JsonDocument.Parse(await reportResponse.Content.ReadAsStringAsync());
        JsonElement report = stored.RootElement.GetProperty("report");
        Assert.Equal("ShadowBenchmark", stored.RootElement.GetProperty("kind").GetString());
        Assert.True(report.GetProperty("allCreatedIndexesDropped").GetBoolean());
        Assert.True(report.GetProperty("improvementPercent").GetDouble() > 50);
        JsonElement byCustomer = report.GetProperty("queries").EnumerateArray().Single(q => q.GetProperty("queryId").GetString() == "by-customer");
        Assert.True(byCustomer.GetProperty("after").GetProperty("medianExecutionMs").GetDouble() < byCustomer.GetProperty("before").GetProperty("medianExecutionMs").GetDouble());
        Assert.True(report.GetProperty("totalIndexSizeBytes").GetInt64() > 0);
        Assert.True(report.GetProperty("whatIf").GetProperty("improvementPercent").GetDouble() > 0);
        Assert.False(string.IsNullOrEmpty(byCustomer.GetProperty("before").GetProperty("planJson").GetString()));
        JsonElement candidates = report.GetProperty("advisor").GetProperty("candidates");
        Assert.Contains(candidates.EnumerateArray(), c => c.GetProperty("decision").GetString() == "Selected");
        Assert.All(candidates.EnumerateArray(), c => Assert.StartsWith("CREATE INDEX", c.GetProperty("createIndexSql").GetString(), StringComparison.Ordinal));
        Assert.Equal(0L, await _db.ScalarAsync<long>(_db.ShadowConnectionString, "SELECT count(*) FROM pg_indexes WHERE indexname LIKE 'qm\\_%'"));

        using HttpResponseMessage history = await client.GetAsync(new Uri("/api/v1/reports?kind=ShadowBenchmark", UriKind.Relative));
        Assert.Contains(jobId.ToString(), await history.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task What_if_simulation_job_with_explicit_indexes_succeeds()
    {
        _db.SkipIfUnavailable();
        using HttpClient client = CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/v1/simulations", UriKind.Relative),
            new
            {
                queries = Workload,
                indexes = new object[]
                {
                    new { table = "public.orders", keyColumns = new[] { new { column = "customer_id" } } },
                    new { table = "orders", keyColumns = new object[] { new { column = "status" }, new { column = "created_at", descending = true } }, includeColumns = new[] { "total" } },
                },
            });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        JsonElement job = await WaitForFinishAsync(client, response.Headers.Location!);
        Assert.Equal("Succeeded", job.GetProperty("state").GetString());
        using HttpResponseMessage reportResponse = await client.GetAsync(new Uri($"/api/v1/reports/{job.GetProperty("reportId").GetGuid()}", UriKind.Relative));
        using JsonDocument stored = JsonDocument.Parse(await reportResponse.Content.ReadAsStringAsync());
        JsonElement report = stored.RootElement.GetProperty("report");
        Assert.Equal(0, report.GetProperty("remainingHypotheticalIndexes").GetInt32());
        Assert.All(report.GetProperty("indexes").EnumerateArray(), i => Assert.True(i.GetProperty("usedByPlanner").GetBoolean()));
        Assert.True(report.GetProperty("improvementPercent").GetDouble() > 50);
    }

    [SkippableFact]
    public async Task Live_advisor_and_explain_work_against_the_target()
    {
        _db.SkipIfUnavailable();
        using HttpClient client = CreateClient();

        using HttpResponseMessage live = await client.PostAsJsonAsync(new Uri("/api/v1/advisor/live", UriKind.Relative), new { queries = Workload, storageBudgetMegabytes = 128.0 });
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        using JsonDocument liveBody = JsonDocument.Parse(await live.Content.ReadAsStringAsync());
        Assert.NotEmpty(liveBody.RootElement.GetProperty("advisor").GetProperty("recommendations").EnumerateArray());
        Assert.True(liveBody.RootElement.GetProperty("verification").GetProperty("improvementPercent").GetDouble() > 0);

        using HttpResponseMessage explain = await client.PostAsJsonAsync(
            new Uri("/api/v1/plans/explain", UriKind.Relative),
            new { sql = "SELECT * FROM orders WHERE created_at::date = '2024-03-01'", analyze = true });
        Assert.Equal(HttpStatusCode.OK, explain.StatusCode);
        using JsonDocument explainBody = JsonDocument.Parse(await explain.Content.ReadAsStringAsync());
        Assert.Contains(explainBody.RootElement.GetProperty("rewrites").EnumerateArray(), r => r.GetProperty("sql").GetString()!.Contains("DATE '2024-03-01' + 1", StringComparison.Ordinal));
        Assert.NotEmpty(explainBody.RootElement.GetProperty("rootCauses").EnumerateArray());

        using HttpResponseMessage rejected = await client.PostAsJsonAsync(new Uri("/api/v1/plans/capture", UriKind.Relative), new { sql = "SELECT nope FROM orders" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
    }

    [SkippableFact]
    public async Task Hub_requires_authentication()
    {
        _db.SkipIfUnavailable();
        await using HubConnection anonymous = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory!.Server.BaseAddress, "hubs/progress"), o =>
            {
                o.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
            })
            .Build();

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => anonymous.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    private HttpClient CreateClient()
    {
        HttpClient client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        return client;
    }

    private HubConnection CreateHub() => new HubConnectionBuilder()
        .WithUrl(new Uri(_factory!.Server.BaseAddress, "hubs/progress"), o =>
        {
            o.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            o.Transports = HttpTransportType.LongPolling;
            o.Headers["X-Api-Key"] = ApiKey;
        })
        .Build();

    private static async Task<JsonElement> WaitForFinishAsync(HttpClient client, Uri location)
    {
        DateTime deadline = DateTime.UtcNow.AddMinutes(2);
        while (true)
        {
            using HttpResponseMessage poll = await client.GetAsync(location);
            poll.EnsureSuccessStatusCode();
            using JsonDocument document = JsonDocument.Parse(await poll.Content.ReadAsStringAsync());
            if (document.RootElement.GetProperty("state").GetString() is "Succeeded" or "Failed" or "Cancelled")
            {
                return document.RootElement.Clone();
            }

            Assert.True(DateTime.UtcNow < deadline, "job did not finish in time");
            await Task.Delay(100);
        }
    }
}
