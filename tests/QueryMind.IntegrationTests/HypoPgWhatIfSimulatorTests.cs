using Microsoft.Extensions.DependencyInjection;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.IntegrationTests.Support;

namespace QueryMind.IntegrationTests;

[Collection(PostgresCollection.Name)]
public sealed class HypoPgWhatIfSimulatorTests
{
    private static readonly RelationName Orders = new("public", "orders");

    private readonly PostgresFixture _db;

    public HypoPgWhatIfSimulatorTests(PostgresFixture db)
    {
        _db = db;
    }

    [SkippableFact]
    public async Task Hypothetical_index_lowers_planner_cost_and_is_cleaned_up()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();
        IWhatIfSimulator simulator = services.GetRequiredService<IWhatIfSimulator>();
        var progress = new RecordingProgress();
        var customer = new IndexCandidate(Orders, [new IndexKeyColumn("customer_id")]);
        var useless = new IndexCandidate(Orders, [new IndexKeyColumn("total")]);

        WhatIfSimulationReport report = await simulator.SimulateAsync(
            new WhatIfSimulationRequest(
                [new SimulationQuery("by-customer", "SELECT id, total FROM orders WHERE customer_id = 42", 100)],
                [customer, useless]),
            progress,
            CancellationToken.None);

        QuerySimulationResult query = Assert.Single(report.Queries);
        Assert.True(query.HypotheticalCost < query.BaselineCost / 10, $"cost {query.BaselineCost} -> {query.HypotheticalCost}");
        Assert.Equal([customer.CanonicalKey], query.UsedIndexes);
        Assert.False(query.UsedGenericPlan);

        HypotheticalIndexResult used = report.Indexes.Single(i => i.Candidate.Equals(customer));
        Assert.True(used.UsedByPlanner);
        Assert.True(used.EstimatedSizeBytes > 1024 * 1024, "300k-row index should be estimated above 1 MiB");
        Assert.True(used.IsolatedWeightedCostReduction > 0);
        Assert.False(report.Indexes.Single(i => i.Candidate.Equals(useless)).UsedByPlanner);

        Assert.Equal(0, report.RemainingHypotheticalIndexes);
        Assert.True(report.ImprovementPercent > 90);
        AssertProgressIsMonotoneToHundred(progress);
        Assert.Equal(0L, await _db.ScalarAsync<long>(_db.TargetConnectionString, "SELECT count(*) FROM pg_indexes WHERE indexname LIKE 'qm\\_%'"));
    }

    [SkippableFact]
    public async Task Parameterised_statements_are_planned_with_generic_plan()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();
        IWhatIfSimulator simulator = services.GetRequiredService<IWhatIfSimulator>();
        var candidate = new IndexCandidate(Orders, [new IndexKeyColumn("created_at")]);

        WhatIfSimulationReport report = await simulator.SimulateAsync(
            new WhatIfSimulationRequest(
                [new SimulationQuery("range", "SELECT id FROM orders WHERE created_at >= $1 AND created_at < $2 ORDER BY created_at LIMIT 20")],
                [candidate]),
            progress: null,
            CancellationToken.None);

        QuerySimulationResult query = Assert.Single(report.Queries);
        Assert.True(query.UsedGenericPlan);
        Assert.Contains(candidate.CanonicalKey, query.UsedIndexes);
        Assert.True(query.HypotheticalCost < query.BaselineCost);
    }

    [SkippableFact]
    public async Task Write_statements_are_planned_without_modifying_data()
    {
        _db.SkipIfUnavailable();
        await using ServiceProvider services = _db.CreateServices();
        IWhatIfSimulator simulator = services.GetRequiredService<IWhatIfSimulator>();

        WhatIfSimulationReport report = await simulator.SimulateAsync(
            new WhatIfSimulationRequest(
                [new SimulationQuery("cancel", "UPDATE orders SET status = 'cancelled' WHERE customer_id = 7", 5)],
                [new IndexCandidate(Orders, [new IndexKeyColumn("customer_id")])]),
            progress: null,
            CancellationToken.None);

        Assert.True(report.Queries[0].HypotheticalCost < report.Queries[0].BaselineCost);
        Assert.Equal(0L, await _db.ScalarAsync<long>(_db.TargetConnectionString, "SELECT count(*) FROM orders WHERE customer_id = 7 AND status = 'cancelled' AND id % 4 <> 3"));
    }

    internal static void AssertProgressIsMonotoneToHundred(RecordingProgress progress)
    {
        IReadOnlyList<Application.Abstractions.OperationProgress> reports = progress.Reports;
        Assert.NotEmpty(reports);
        for (int i = 1; i < reports.Count; i++)
        {
            Assert.True(reports[i].Percent >= reports[i - 1].Percent, $"progress went back from {reports[i - 1].Percent} to {reports[i].Percent}");
        }

        Assert.Equal(100, reports[^1].Percent);
    }
}
