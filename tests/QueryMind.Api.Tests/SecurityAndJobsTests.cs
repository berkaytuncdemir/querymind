using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace QueryMind.Api.Tests;

public sealed class SecurityAndJobsTests : IClassFixture<QueryMindApiFactory>
{
    private static readonly Uri Analyze = new("/api/v1/plans/analyze", UriKind.Relative);

    private const string Plan = """[{"Plan": {"Node Type": "Seq Scan", "Relation Name": "orders", "Startup Cost": 0, "Total Cost": 10, "Plan Rows": 1, "Plan Width": 4}}]""";

    private readonly QueryMindApiFactory _factory;

    public SecurityAndJobsTests(QueryMindApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Requests_without_credentials_are_rejected()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(Analyze, new { explainJson = Plan });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_api_key_is_rejected()
    {
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "not-a-valid-key-0000000000");

        using HttpResponseMessage response = await client.PostAsJsonAsync(Analyze, new { explainJson = Plan });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_is_anonymous()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Api_key_can_be_exchanged_for_a_working_jwt()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage tokenResponse = await client.PostAsJsonAsync(new Uri("/api/v1/auth/token", UriKind.Relative), new { apiKey = QueryMindApiFactory.ApiKey });
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        using JsonDocument token = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
        string accessToken = token.RootElement.GetProperty("accessToken").GetString()!;
        Assert.Equal("Bearer", token.RootElement.GetProperty("tokenType").GetString());
        Assert.True(token.RootElement.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(30));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using HttpResponseMessage jobs = await client.GetAsync(new Uri("/api/v1/jobs", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, jobs.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken[..^4] + "AAAA");
        using HttpResponseMessage tampered = await client.GetAsync(new Uri("/api/v1/jobs", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);
    }

    [Fact]
    public async Task Token_endpoint_rejects_unknown_keys()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/v1/auth/token", UriKind.Relative), new { apiKey = "wrong-wrong-wrong-wrong" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Explain_returns_rule_based_root_causes_and_rewrites()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();
        const string analyzed = """
            [{"Plan": {"Node Type": "Seq Scan", "Relation Name": "orders", "Alias": "orders",
              "Startup Cost": 0.00, "Total Cost": 23334.00, "Plan Rows": 9, "Plan Width": 14,
              "Actual Startup Time": 0.4, "Actual Total Time": 61.4, "Actual Rows": 11, "Actual Loops": 1,
              "Filter": "(orders.customer_id = 42)", "Rows Removed by Filter": 999989},
              "Planning Time": 0.15, "Triggers": [], "Execution Time": 61.5}]
            """;

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/v1/plans/explain", UriKind.Relative),
            new { sql = "SELECT * FROM orders WHERE customer_id NOT IN (SELECT customer_id FROM blocked)", explainJson = analyzed });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("rule-based", body.RootElement.GetProperty("provider").GetString());
        Assert.False(body.RootElement.GetProperty("isAiGenerated").GetBoolean());
        Assert.Equal("SelectiveSequentialScan", body.RootElement.GetProperty("rootCauses")[0].GetProperty("code").GetString());
        Assert.Contains("NOT EXISTS", body.RootElement.GetProperty("rewrites")[0].GetProperty("sql").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Database_backed_endpoints_report_503_when_no_database_is_configured()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/v1/plans/capture", UriKind.Relative),
            new { sql = "SELECT 1" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("not configured", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capture_refuses_analyze_for_writes()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/v1/plans/capture", UriKind.Relative),
            new { sql = "DELETE FROM orders", analyze = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Benchmark_job_without_database_fails_and_is_queryable()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/v1/benchmarks", UriKind.Relative),
            new
            {
                queries = new[] { new { id = "q1", sql = "SELECT * FROM orders WHERE customer_id = 1", frequency = 1.0 } },
                indexes = new[] { new { table = "orders", keyColumns = new[] { new { column = "customer_id" } } } },
            });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        using JsonDocument accepted = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ShadowBenchmark", accepted.RootElement.GetProperty("kind").GetString());

        JsonElement job = await WaitForFinishAsync(client, response.Headers.Location!);
        Assert.Equal("Failed", job.GetProperty("state").GetString());
        Assert.Contains("database is not configured", job.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(QueryMindApiFactory.ClientName, job.GetProperty("requestedBy").GetString());
    }

    [Fact]
    public async Task Seed_job_validates_scale_and_reports_progress_kind()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();
        var seed = new Uri("/api/v1/database/seed", UriKind.Relative);

        using HttpResponseMessage invalid = await client.PostAsJsonAsync(seed, new { scale = 99.0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using HttpResponseMessage accepted = await client.PostAsJsonAsync(seed, new { scale = 0.01, replace = true });
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
        Assert.Equal("DataSeed", body.RootElement.GetProperty("kind").GetString());

        JsonElement job = await WaitForFinishAsync(client, accepted.Headers.Location!);
        Assert.Equal("Failed", job.GetProperty("state").GetString());
        Assert.Contains("not configured", job.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal("seed.progress", QueryMind.Api.Jobs.JobWorker.ProgressEvent(QueryMind.Api.Jobs.JobKind.DataSeed));
    }

    [Fact]
    public async Task Invalid_job_requests_are_rejected_synchronously()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/v1/simulations", UriKind.Relative),
            new { queries = new[] { new { id = "a", sql = "SELECT 1" }, new { id = "a", sql = "SELECT 2" } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_jobs_and_reports_return_404()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();

        using HttpResponseMessage job = await client.GetAsync(new Uri($"/api/v1/jobs/{Guid.NewGuid()}", UriKind.Relative));
        using HttpResponseMessage report = await client.GetAsync(new Uri($"/api/v1/reports/{Guid.NewGuid()}", UriKind.Relative));
        using HttpResponseMessage list = await client.GetAsync(new Uri("/api/v1/reports?kind=ShadowBenchmark", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, job.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, report.StatusCode);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
    }

    [Fact]
    public async Task Database_status_lists_unconfigured_roles()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/api/v1/database/status", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, body.RootElement.GetArrayLength());
        Assert.All(body.RootElement.EnumerateArray(), s => Assert.False(s.GetProperty("configured").GetBoolean()));
    }

    internal static async Task<JsonElement> WaitForFinishAsync(HttpClient client, Uri location)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            using HttpResponseMessage poll = await client.GetAsync(location);
            poll.EnsureSuccessStatusCode();
            using JsonDocument document = JsonDocument.Parse(await poll.Content.ReadAsStringAsync());
            string state = document.RootElement.GetProperty("state").GetString()!;
            if (state is "Succeeded" or "Failed" or "Cancelled")
            {
                return document.RootElement.Clone();
            }

            Assert.True(DateTime.UtcNow < deadline, "job did not finish in time");
            await Task.Delay(50);
        }
    }
}

public sealed class RateLimitingTests : IClassFixture<RateLimitedApiFactory>
{
    private readonly RateLimitedApiFactory _factory;

    public RateLimitingTests(RateLimitedApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Exceeding_the_per_client_budget_returns_429_with_retry_after()
    {
        using HttpClient client = _factory.CreateAuthenticatedClient();
        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (int i = 0; i <= RateLimitedApiFactory.Limit; i++)
        {
            last?.Dispose();
            last = await client.GetAsync(new Uri("/api/v1/jobs", UriKind.Relative));
            statuses.Add(last.StatusCode);
        }

        Assert.All(statuses.Take(RateLimitedApiFactory.Limit), s => Assert.Equal(HttpStatusCode.OK, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
        Assert.True(last!.Headers.Contains("Retry-After"));
        Assert.Equal("application/problem+json", last.Content.Headers.ContentType?.MediaType);
        last.Dispose();

        using HttpResponseMessage health = await client.GetAsync(new Uri("/health", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }
}
