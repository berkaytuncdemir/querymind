using Microsoft.Extensions.DependencyInjection;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Live;
using QueryMind.Domain.Common;
using QueryMind.Domain.Statistics;
using QueryMind.IntegrationTests.Support;

namespace QueryMind.IntegrationTests;

[Collection(PostgresCollection.Name)]
public sealed class LiveAdvisorTests
{
    private readonly PostgresFixture _db;

    public LiveAdvisorTests(PostgresFixture db)
    {
        _db = db;
    }

    [SkippableFact]
    public async Task Statistics_are_read_from_the_catalog()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();

        StatisticsCatalog catalog = await services.GetRequiredService<IStatisticsSource>()
            .CollectAsync([new RelationName("public", "orders"), new RelationName("public", "missing")], CancellationToken.None);

        TableStatistics orders = Assert.Single(catalog.Tables);
        Assert.InRange(orders.RowCount, PostgresFixture.OrderCount * 0.95, PostgresFixture.OrderCount * 1.05);
        Assert.True(orders.PageCount > 1000);
        Assert.True(orders.AllVisibleFraction > 0.9, "VACUUM ANALYZE marks the pages all-visible");
        ColumnStatistics customer = orders.FindColumn("customer_id")!;
        Assert.Equal(4, customer.AverageWidthBytes);
        Assert.InRange(customer.ResolveDistinctValues(orders.RowCount), 10_000, 25_000);
        Assert.Equal(-1, orders.FindColumn("id")!.DistinctValues);
        ExistingIndex pk = Assert.Single(orders.ExistingIndexes);
        Assert.True(pk.IsUnique);
        Assert.Equal(["id"], pk.KeyColumns);
    }

    [SkippableFact]
    public async Task Live_advisor_recommends_and_verifies_with_hypopg()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();
        var progress = new RecordingProgress();

        LiveAdvisorResult result = await services.GetRequiredService<LiveWorkloadAdvisor>().RecommendAsync(
            new LiveAdvisorRequest(
                [
                    new LiveWorkloadQuery("by-customer", "SELECT id, total FROM orders WHERE customer_id = $1", 500),
                    new LiveWorkloadQuery("recent-paid", "SELECT id, total FROM orders WHERE status = 'paid' ORDER BY created_at DESC LIMIT 20", 50),
                    new LiveWorkloadQuery("insert", "INSERT INTO orders (id, customer_id, status, total, created_at) VALUES (1000001, 1, 'new', 10, now())", 20, 1),
                ],
                StorageBudgetBytes: 256L * 1024 * 1024),
            progress,
            CancellationToken.None);

        Assert.NotEmpty(result.Report.Recommendations);
        Assert.Contains(result.Report.Recommendations, r => r.Candidate.KeyColumns[0].Column == "customer_id");
        Assert.True(result.Report.ImprovementPercent > 0);
        Assert.NotNull(result.Verification);
        Assert.Equal(0, result.Verification.RemainingHypotheticalIndexes);
        Assert.True(result.Verification.ImprovementPercent > 0);
        Assert.Contains(result.Verification.Queries, q => q.QueryId == "by-customer" && q.UsedIndexes.Count > 0);
        HypoPgWhatIfSimulatorTests.AssertProgressIsMonotoneToHundred(progress);
    }

    [SkippableFact]
    public async Task Plan_capture_with_analyze_rolls_back_writes()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();

        string json = await services.GetRequiredService<IPlanSource>().ExplainAsync("DELETE FROM orders WHERE id = 5", analyze: true, CancellationToken.None);

        Assert.Contains("\"Actual Rows\"", json, StringComparison.Ordinal);
        Assert.Equal(1L, await _db.ScalarAsync<long>(_db.TargetConnectionString, "SELECT count(*) FROM orders WHERE id = 5"));
    }

    [SkippableFact]
    public async Task Database_status_reports_both_roles()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();

        IReadOnlyList<DatabaseStatus> status = await services.GetRequiredService<IDatabaseStatusProbe>().ProbeAsync(CancellationToken.None);

        DatabaseStatus target = status.Single(s => s.Role == "target");
        Assert.True(target.Reachable);
        Assert.Equal(_db.TargetDatabase, target.Database);
        Assert.NotNull(target.HypoPgVersion);
        DatabaseStatus shadow = status.Single(s => s.Role == "shadow");
        Assert.True(shadow.Reachable);
        Assert.Null(shadow.HypoPgVersion);
    }
}
