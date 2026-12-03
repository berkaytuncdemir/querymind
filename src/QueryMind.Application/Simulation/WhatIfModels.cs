using QueryMind.Application.Abstractions;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;

namespace QueryMind.Application.Simulation;

/// <summary>A workload statement evaluated by the what-if simulator or the shadow benchmark.</summary>
public sealed record SimulationQuery
{
    public SimulationQuery(string id, string sql, double frequency = 1)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new DomainException("Query id must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new DomainException($"Query '{id}' has no SQL text.");
        }

        if (!double.IsFinite(frequency) || frequency <= 0)
        {
            throw new DomainException($"Frequency of query '{id}' must be a positive number.");
        }

        Id = id;
        Sql = sql;
        Frequency = frequency;
    }

    public string Id { get; }

    public string Sql { get; }

    public double Frequency { get; }
}

public sealed record WhatIfSimulationRequest
{
    public WhatIfSimulationRequest(IReadOnlyList<SimulationQuery> queries, IReadOnlyList<IndexCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(candidates);
        if (queries.Count == 0)
        {
            throw new DomainException("A simulation needs at least one query.");
        }

        if (candidates.Count == 0)
        {
            throw new DomainException("A simulation needs at least one candidate index.");
        }

        if (queries.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != queries.Count)
        {
            throw new DomainException("Query ids must be unique.");
        }

        Queries = queries;
        Candidates = candidates.Distinct().ToList();
    }

    public IReadOnlyList<SimulationQuery> Queries { get; }

    public IReadOnlyList<IndexCandidate> Candidates { get; }
}

/// <summary>Planner cost of one statement before and after the hypothetical indexes were registered.</summary>
public sealed record QuerySimulationResult(
    string QueryId,
    double Frequency,
    double BaselineCost,
    double HypotheticalCost,
    IReadOnlyList<string> UsedIndexes,
    bool UsedGenericPlan,
    string BaselinePlanJson,
    string HypotheticalPlanJson)
{
    public double CostReduction => BaselineCost - HypotheticalCost;

    public double ImprovementPercent => BaselineCost > 0 ? CostReduction / BaselineCost * 100 : 0;
}

/// <summary>A candidate as seen by HypoPG: its estimated on-disk size and its isolated effect on the workload.</summary>
public sealed record HypotheticalIndexResult(
    IndexCandidate Candidate,
    string HypotheticalName,
    long EstimatedSizeBytes,
    IReadOnlyList<string> UsedByQueryIds,
    double IsolatedWeightedCostReduction)
{
    public bool UsedByPlanner => UsedByQueryIds.Count > 0;
}

public sealed record WhatIfSimulationReport(
    string HypoPgVersion,
    IReadOnlyList<QuerySimulationResult> Queries,
    IReadOnlyList<HypotheticalIndexResult> Indexes,
    int RemainingHypotheticalIndexes,
    TimeSpan Duration)
{
    public double BaselineWorkloadCost => Queries.Sum(q => q.Frequency * q.BaselineCost);

    public double HypotheticalWorkloadCost => Queries.Sum(q => q.Frequency * q.HypotheticalCost);

    public double ImprovementPercent => BaselineWorkloadCost > 0
        ? (BaselineWorkloadCost - HypotheticalWorkloadCost) / BaselineWorkloadCost * 100
        : 0;

    public long TotalHypotheticalSizeBytes => Indexes.Sum(i => i.EstimatedSizeBytes);
}

/// <summary>
/// Evaluates candidate indexes with the real PostgreSQL planner without building them
/// (HypoPG hypothetical indexes, session local, no disk I/O).
/// </summary>
public interface IWhatIfSimulator
{
    Task<WhatIfSimulationReport> SimulateAsync(
        WhatIfSimulationRequest request,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}
