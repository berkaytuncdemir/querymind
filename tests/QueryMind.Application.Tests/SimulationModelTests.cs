using QueryMind.Application.Abstractions;
using QueryMind.Application.Benchmarking;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;

namespace QueryMind.Application.Tests;

public sealed class SimulationModelTests
{
    private static readonly IndexCandidate Index = new(new RelationName("public", "orders"), [new IndexKeyColumn("customer_id")]);

    [Theory]
    [InlineData("", "SELECT 1", 1)]
    [InlineData("q", " ", 1)]
    [InlineData("q", "SELECT 1", 0)]
    [InlineData("q", "SELECT 1", double.NaN)]
    public void Invalid_simulation_queries_are_rejected(string id, string sql, double frequency)
        => Assert.Throws<DomainException>(() => new SimulationQuery(id, sql, frequency));

    [Fact]
    public void Requests_validate_their_shape()
    {
        var query = new SimulationQuery("q", "SELECT 1");
        Assert.Throws<DomainException>(() => new WhatIfSimulationRequest([], [Index]));
        Assert.Throws<DomainException>(() => new WhatIfSimulationRequest([query], []));
        Assert.Throws<DomainException>(() => new WhatIfSimulationRequest([query, query], [Index]));
        Assert.Single(new WhatIfSimulationRequest([query], [Index, Index]).Candidates);

        Assert.Throws<DomainException>(() => new ShadowBenchmarkRequest([query], [Index], iterations: 0));
        Assert.Throws<DomainException>(() => new ShadowBenchmarkRequest([query], [Index], iterations: ShadowBenchmarkRequest.MaxIterations + 1));
        Assert.Throws<DomainException>(() => new ShadowBenchmarkRequest([query], [Index], warmupIterations: -1));
        Assert.Throws<DomainException>(() => new ShadowBenchmarkRequest([query], []));
    }

    [Fact]
    public void Reports_aggregate_frequency_weighted_results()
    {
        var whatIf = new WhatIfSimulationReport(
            "1.4.0",
            [
                new QuerySimulationResult("a", 10, 100, 10, [Index.CanonicalKey], false, "[]", "[]"),
                new QuerySimulationResult("b", 1, 50, 50, [], false, "[]", "[]"),
            ],
            [new HypotheticalIndexResult(Index, "<1>btree", 4096, ["a"], 900)],
            0,
            TimeSpan.FromSeconds(1));
        Assert.Equal(1050, whatIf.BaselineWorkloadCost);
        Assert.Equal(150, whatIf.HypotheticalWorkloadCost);
        Assert.Equal(900.0 / 1050 * 100, whatIf.ImprovementPercent, 6);
        Assert.Equal(90, whatIf.Queries[0].ImprovementPercent);
        Assert.Equal(4096, whatIf.TotalHypotheticalSizeBytes);

        ExecutionMeasurement before = new(100, 90, 110, 0.1, 10, 990, 5000, [], "[]");
        ExecutionMeasurement after = new(2, 1, 3, 0.1, 4, 0, 8, [Index.Name], "[]");
        var benchmark = new ShadowBenchmarkReport(
            "shadow_db",
            3,
            1,
            [new QueryBenchmarkResult("a", 5, false, before, after)],
            [new BuiltIndexResult(Index, Index.Name, 8192, 12, PreExisting: false, Dropped: true)],
            TimeSpan.FromSeconds(2));
        Assert.Equal(500, benchmark.WeightedBeforeMs);
        Assert.Equal(10, benchmark.WeightedAfterMs);
        Assert.Equal(98, benchmark.ImprovementPercent);
        Assert.Equal(50, benchmark.Queries[0].Speedup);
        Assert.Equal(996, benchmark.Queries[0].BlocksSaved);
        Assert.Equal(0.01, before.SharedHitRatio, 6);
        Assert.True(benchmark.AllCreatedIndexesDropped);
    }

    [Fact]
    public void Progress_helpers_map_sub_ranges()
    {
        var reports = new List<OperationProgress>();
        var sink = new Sink(reports);

        new ProgressScope(sink, 20, 40).Report(1, 4, "stage", "m");
        new ProgressRange(sink, 50, 100).Report(OperationProgress.Create(50, "inner", "n"));
        new ProgressScope(sink, 0, 10).Report(0, 0, "empty", "done");

        Assert.Equal([25, 75, 10], reports.Select(r => r.Percent));
        Assert.Equal(100, OperationProgress.Create(250, "s", "m").Percent);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProgressScope(sink, 50, 40));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProgressRange(sink, -1, 40));
    }

    private sealed class Sink : IProgress<OperationProgress>
    {
        private readonly List<OperationProgress> _reports;

        public Sink(List<OperationProgress> reports)
        {
            _reports = reports;
        }

        public void Report(OperationProgress value) => _reports.Add(value);
    }
}
