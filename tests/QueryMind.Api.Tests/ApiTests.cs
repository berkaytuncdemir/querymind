using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace QueryMind.Api.Tests;

public sealed class ApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string SeqScanPlan = """
        [{"Plan": {"Node Type": "Seq Scan", "Relation Name": "orders", "Alias": "orders",
          "Startup Cost": 0.00, "Total Cost": 23334.00, "Plan Rows": 9, "Plan Width": 14,
          "Actual Startup Time": 0.4, "Actual Total Time": 61.4, "Actual Rows": 11, "Actual Loops": 1,
          "Filter": "(orders.customer_id = 42)", "Rows Removed by Filter": 999989,
          "Shared Hit Blocks": 2112, "Shared Read Blocks": 6222},
          "Planning Time": 0.15, "Triggers": [], "Execution Time": 61.5}]
        """;

    private readonly WebApplicationFactory<Program> _factory;

    public ApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Health_endpoint_reports_ok()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("ok", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_returns_graph_and_findings()
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/v1/plans/analyze", UriKind.Relative), new { explainJson = SeqScanPlan });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement node = body.RootElement.GetProperty("graph").GetProperty("nodes")[0];
        Assert.Equal("Seq Scan on orders", node.GetProperty("label").GetString());
        Assert.Equal("SeqScan", node.GetProperty("kind").GetString());
        Assert.Equal("SelectiveSequentialScan", body.RootElement.GetProperty("findings")[0].GetProperty("code").GetString());
        Assert.True(body.RootElement.GetProperty("isAnalyzed").GetBoolean());
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("")]
    public async Task Analyze_rejects_invalid_plans_with_problem_details(string explain)
    {
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/v1/plans/analyze", UriKind.Relative), new { explainJson = explain });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Recommend_returns_ranked_indexes()
    {
        using HttpClient client = _factory.CreateClient();
        var request = new
        {
            queries = new[]
            {
                new { id = "by_customer", sql = "SELECT * FROM orders WHERE customer_id = $1", frequency = 1000.0, explainJson = SeqScanPlan },
            },
            tables = new[]
            {
                new
                {
                    table = "public.orders",
                    rowCount = 1_000_000.0,
                    pageCount = 8334L,
                    columns = new[] { new { name = "customer_id", averageWidthBytes = 8, distinctValues = 100_000.0 } },
                },
            },
            storageBudgetMegabytes = 256.0,
        };

        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/v1/advisor/recommend", UriKind.Relative), request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement recommendation = Assert.Single(body.RootElement.GetProperty("recommendations").EnumerateArray());
        Assert.Equal("public.orders(customer_id ASC)", recommendation.GetProperty("definition").GetString());
        Assert.StartsWith("CREATE INDEX CONCURRENTLY", recommendation.GetProperty("createIndexSql").GetString(), StringComparison.Ordinal);
        Assert.True(body.RootElement.GetProperty("improvementPercent").GetDouble() > 99);
        Assert.Equal(2, body.RootElement.GetProperty("strategies").GetArrayLength());
    }

    [Fact]
    public async Task Recommend_rejects_invalid_workloads()
    {
        using HttpClient client = _factory.CreateClient();
        var request = new
        {
            queries = new[] { new { id = "bad", sql = "DROP TABLE orders", frequency = 1.0 } },
            tables = Array.Empty<object>(),
            storageBudgetMegabytes = 10.0,
        };

        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/v1/advisor/recommend", UriKind.Relative), request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("bad", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
