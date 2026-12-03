using Microsoft.Extensions.DependencyInjection;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Benchmarking;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.IntegrationTests.Support;

namespace QueryMind.IntegrationTests;

[Collection(PostgresCollection.Name)]
public sealed class ShadowBenchmarkRunnerTests
{
    private static readonly RelationName Orders = new("public", "orders");

    private readonly PostgresFixture _db;

    public ShadowBenchmarkRunnerTests(PostgresFixture db)
    {
        _db = db;
    }

    [SkippableFact]
    public async Task Benchmark_measures_real_speedup_and_drops_its_indexes()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();
        IShadowBenchmarkRunner runner = services.GetRequiredService<IShadowBenchmarkRunner>();
        var progress = new RecordingProgress();
        var index = new IndexCandidate(Orders, [new IndexKeyColumn("customer_id")]);
        long ordersBefore = await _db.ScalarAsync<long>(_db.ShadowConnectionString, "SELECT count(*) FROM orders WHERE status = 'cancelled'");

        ShadowBenchmarkReport report = await runner.RunAsync(
            new ShadowBenchmarkRequest(
                [
                    new SimulationQuery("by-customer", "SELECT id, total FROM orders WHERE customer_id = 42", 50),
                    new SimulationQuery("cancel", "UPDATE orders SET status = 'cancelled' WHERE customer_id = 43", 1),
                ],
                [index],
                iterations: 3,
                warmupIterations: 1),
            progress,
            CancellationToken.None);

        QueryBenchmarkResult read = report.Queries.Single(q => q.QueryId == "by-customer");
        Assert.False(read.IsWrite);
        Assert.Empty(read.Before.IndexesUsed);
        Assert.Equal([index.Name], read.After.IndexesUsed);
        Assert.True(read.After.MedianExecutionMs < read.Before.MedianExecutionMs, $"{read.Before.MedianExecutionMs} -> {read.After.MedianExecutionMs} ms");
        Assert.True(read.Before.SharedBlocksTouched > 1000, "a sequential scan of orders touches thousands of pages");
        Assert.True(read.After.SharedBlocksTouched < read.Before.SharedBlocksTouched / 10);
        Assert.True(read.Speedup > 1);
        Assert.True(report.Queries.Single(q => q.QueryId == "cancel").IsWrite);

        BuiltIndexResult built = Assert.Single(report.Indexes);
        Assert.False(built.PreExisting);
        Assert.True(built.Dropped);
        Assert.True(built.SizeBytes > 1024 * 1024);
        Assert.True(built.BuildTimeMs > 0);
        Assert.True(report.AllCreatedIndexesDropped);
        Assert.True(report.ImprovementPercent > 50);
        Assert.Equal(_db.ShadowDatabase, report.ShadowDatabase);

        Assert.Null(await _db.ScalarAsync<object>(_db.ShadowConnectionString, $"SELECT to_regclass('public.{index.Name}')::oid"));
        Assert.Equal(ordersBefore, await _db.ScalarAsync<long>(_db.ShadowConnectionString, "SELECT count(*) FROM orders WHERE status = 'cancelled'"));
        HypoPgWhatIfSimulatorTests.AssertProgressIsMonotoneToHundred(progress);
        Assert.Contains(progress.Reports, p => p.Stage == "build-indexes");
        Assert.Contains(progress.Reports, p => p.Stage == "measure-after");
    }

    [SkippableFact]
    public async Task Pre_existing_indexes_are_measured_but_not_dropped()
    {
        _db.SkipIfUnavailable();
        var index = new IndexCandidate(Orders, [new IndexKeyColumn("status"), new IndexKeyColumn("created_at")]);
        await PostgresFixture.ExecuteAsync(_db.ShadowConnectionString, index.ToCreateIndexSql());
        try
        {
            await using ServiceProvider services = _db.CreateServices();
            ShadowBenchmarkReport report = await services.GetRequiredService<IShadowBenchmarkRunner>().RunAsync(
                new ShadowBenchmarkRequest([new SimulationQuery("q", "SELECT count(*) FROM orders WHERE status = 'paid' AND created_at < '2024-02-01'")], [index], iterations: 1, warmupIterations: 0),
                progress: null,
                CancellationToken.None);

            BuiltIndexResult built = Assert.Single(report.Indexes);
            Assert.True(built.PreExisting);
            Assert.False(built.Dropped);
            Assert.NotNull(await _db.ScalarAsync<object>(_db.ShadowConnectionString, $"SELECT to_regclass('public.{index.Name}')::oid"));
        }
        finally
        {
            await PostgresFixture.ExecuteAsync(_db.ShadowConnectionString, $"DROP INDEX IF EXISTS public.{index.Name}");
        }
    }

    [SkippableFact]
    public async Task Invalid_statements_fail_before_any_index_is_built()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();
        var index = new IndexCandidate(Orders, [new IndexKeyColumn("total")]);

        QueryExecutionException error = await Assert.ThrowsAsync<QueryExecutionException>(() => services.GetRequiredService<IShadowBenchmarkRunner>().RunAsync(
            new ShadowBenchmarkRequest([new SimulationQuery("broken", "SELECT missing_column FROM orders")], [index]),
            progress: null,
            CancellationToken.None));

        Assert.Equal("broken", error.QueryId);
        Assert.Null(await _db.ScalarAsync<object>(_db.ShadowConnectionString, $"SELECT to_regclass('public.{index.Name}')::oid"));
    }

    [SkippableFact]
    public async Task Parameterised_statements_are_rejected()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();

        await Assert.ThrowsAsync<QueryExecutionException>(() => services.GetRequiredService<IShadowBenchmarkRunner>().RunAsync(
            new ShadowBenchmarkRequest([new SimulationQuery("p", "SELECT * FROM orders WHERE id = $1")], [new IndexCandidate(Orders, [new IndexKeyColumn("total")])]),
            progress: null,
            CancellationToken.None));
    }
}
