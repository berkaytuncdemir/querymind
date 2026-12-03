using QueryMind.Application.Abstractions;
using QueryMind.Application.Advisor;
using QueryMind.Application.Simulation;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Common;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Live;

/// <summary>A workload statement given as plain SQL; its plan and statistics are captured from the target database.</summary>
public sealed record LiveWorkloadQuery(string Id, string Sql, double Frequency = 1, double? RowsAffectedPerExecution = null);

public sealed record LiveAdvisorRequest(IReadOnlyList<LiveWorkloadQuery> Queries, long StorageBudgetBytes, bool VerifyWithHypoPg = true, double WritePenaltyWeight = 1.0);

public sealed record LiveAdvisorResult(IndexAdvisorReport Report, WhatIfSimulationReport? Verification, StatisticsCatalog Statistics);

/// <summary>
/// End-to-end advisor against a live database: captures <c>EXPLAIN</c> plans and planner statistics from the
/// target, runs the workload-aware selection and (optionally) verifies the chosen set with HypoPG.
/// </summary>
public sealed class LiveWorkloadAdvisor
{
    private readonly IPlanSource _plans;
    private readonly IStatisticsSource _statistics;
    private readonly IWhatIfSimulator _simulator;
    private readonly WorkloadBuilder _builder;
    private readonly IndexAdvisor _advisor;

    public LiveWorkloadAdvisor(IPlanSource plans, IStatisticsSource statistics, IWhatIfSimulator simulator, WorkloadBuilder builder, IndexAdvisor advisor)
    {
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
        _simulator = simulator ?? throw new ArgumentNullException(nameof(simulator));
        _builder = builder ?? throw new ArgumentNullException(nameof(builder));
        _advisor = advisor ?? throw new ArgumentNullException(nameof(advisor));
    }

    public async Task<LiveAdvisorResult> RecommendAsync(LiveAdvisorRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Queries is null || request.Queries.Count == 0)
        {
            throw new DomainException("At least one query is required.");
        }

        bool verify = request.VerifyWithHypoPg;
        var capture = new ProgressScope(progress, 0, verify ? 40 : 80);
        var inputs = new List<WorkloadQueryInput>(request.Queries.Count);
        for (int i = 0; i < request.Queries.Count; i++)
        {
            LiveWorkloadQuery query = request.Queries[i];
            capture.Report(i, request.Queries.Count, "capture-plans", $"EXPLAIN {query.Id}");
            string json = await _plans.ExplainAsync(query.Sql, analyze: false, cancellationToken).ConfigureAwait(false);
            inputs.Add(new WorkloadQueryInput(query.Id, query.Sql, query.Frequency, json, query.RowsAffectedPerExecution));
        }

        capture.Report(request.Queries.Count, request.Queries.Count, "capture-plans", "Plans captured");
        Workload workload = _builder.Build(inputs);
        var relations = new HashSet<RelationName>();
        foreach (WorkloadQuery query in workload.Queries)
        {
            if (query.Plan is not null)
            {
                relations.UnionWith(query.Plan.ReferencedRelations());
            }

            if (query.TargetRelation is not null)
            {
                relations.Add(query.TargetRelation);
            }
        }

        StatisticsCatalog catalog = await _statistics.CollectAsync(relations, cancellationToken).ConfigureAwait(false);
        progress?.Report(OperationProgress.Create(verify ? 45 : 90, "select", "Running workload-aware index selection"));
        IndexAdvisorReport report = _advisor.Recommend(workload, catalog, new AdvisorOptions(request.StorageBudgetBytes) { WritePenaltyWeight = request.WritePenaltyWeight });

        WhatIfSimulationReport? verification = null;
        if (verify && report.Recommendations.Count > 0)
        {
            var simulation = new WhatIfSimulationRequest(
                request.Queries.Select(q => new SimulationQuery(q.Id, q.Sql, q.Frequency)).ToList(),
                report.Recommendations.Select(r => r.Candidate).ToList());
            verification = await _simulator.SimulateAsync(simulation, new ProgressRange(progress, 50, 100), cancellationToken).ConfigureAwait(false);
        }

        progress?.Report(OperationProgress.Create(100, "completed", $"{report.Recommendations.Count} index(es) recommended"));
        return new LiveAdvisorResult(report, verification, catalog);
    }
}
