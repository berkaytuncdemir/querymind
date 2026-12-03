using QueryMind.Application.Costing;
using QueryMind.Application.Indexing;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Selection;

/// <summary>Builds the <see cref="WorkloadCostModel"/>: sizes, the sparse benefit matrix and write profiles.</summary>
public sealed class WorkloadCostModelBuilder
{
    private readonly IWhatIfCostEstimator _estimator;
    private readonly WritePenaltyModel _writeModel;

    public WorkloadCostModelBuilder(IWhatIfCostEstimator estimator, WritePenaltyModel writeModel)
    {
        _estimator = estimator ?? throw new ArgumentNullException(nameof(estimator));
        _writeModel = writeModel ?? throw new ArgumentNullException(nameof(writeModel));
    }

    public WorkloadCostModel Build(
        Workload workload,
        IReadOnlyList<ScanAccess> accesses,
        IReadOnlyList<GeneratedCandidate> candidates,
        StatisticsCatalog statistics,
        double writePenaltyWeight = 1.0)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(accesses);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(statistics);

        var profiles = new List<CandidateProfile>(candidates.Count);
        var maintenance = new List<MaintainedIndex>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            GeneratedCandidate generated = candidates[i];
            TableStatistics table = statistics.Find(generated.Candidate.Relation)
                ?? throw new InvalidOperationException($"Candidate {generated.Candidate} references a table without statistics.");
            profiles.Add(new CandidateProfile(i, generated.Candidate, IndexSizeEstimator.Estimate(generated.Candidate, table), generated.Origins, generated.SourceQueryIds));
            maintenance.Add(new MaintainedIndex(_writeModel.MaintenanceCost(generated.Candidate, table), generated.Candidate.AllColumns.ToHashSet(StringComparer.Ordinal)));
        }

        Dictionary<string, double> frequencies = workload.Queries.ToDictionary(q => q.Id, q => q.Frequency, StringComparer.Ordinal);
        var rows = new List<AccessBenefitRow>(accesses.Count);
        foreach (ScanAccess access in accesses)
        {
            if (!frequencies.TryGetValue(access.QueryId, out double frequency))
            {
                throw new InvalidOperationException($"Scan access references unknown query '{access.QueryId}'.");
            }

            TableStatistics? table = statistics.Find(access.Relation);
            var estimates = new Dictionary<int, AccessCostEstimate>();
            if (table is not null)
            {
                foreach (CandidateProfile profile in profiles)
                {
                    if (!profile.Candidate.Relation.Equals(access.Relation))
                    {
                        continue;
                    }

                    AccessCostEstimate estimate = _estimator.Estimate(access, profile.Candidate, table);
                    if (estimate.Benefit > 0)
                    {
                        estimates[profile.Index] = estimate;
                    }
                }
            }

            rows.Add(new AccessBenefitRow(access, frequency, estimates));
        }

        var writes = new List<WriteProfile>();
        foreach (WorkloadQuery query in workload.Writes)
        {
            TableStatistics? table = statistics.Find(query.TargetRelation!);
            if (table is null)
            {
                continue;
            }

            List<MaintainedIndex> existing = table.ExistingIndexes
                .Select(index => new MaintainedIndex(_writeModel.MaintenanceCost(index, table), index.AllColumns.ToHashSet(StringComparer.Ordinal)))
                .ToList();
            writes.Add(new WriteProfile(query.Id, query.Kind, query.TargetRelation!, query.Frequency, RowsAffected(query), query.UpdatedColumns, existing));
        }

        List<QueryBaseline> baselines = workload.Queries
            .Select(q => new QueryBaseline(q.Id, q.Kind, q.Frequency, q.Plan?.Root.Estimate.TotalCost ?? 0))
            .ToList();

        return new WorkloadCostModel(profiles, rows, writes, baselines, maintenance, _writeModel, writePenaltyWeight);
    }

    /// <summary>
    /// Rows written per execution. ModifyTable reports 0 actual rows unless RETURNING is used, so the
    /// row count is taken from its input node.
    /// </summary>
    public static double RowsAffected(WorkloadQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.RowsAffectedPerExecution is double explicitRows)
        {
            return explicitRows;
        }

        PlanNode? modify = query.Plan?.Nodes.FirstOrDefault(n => n.Kind == PlanOperatorKind.ModifyTable);
        if (modify is null)
        {
            return 1;
        }

        PlanNode? input = modify.Children.FirstOrDefault(c => c.ParentRelationship is null or "Outer" or "Member");
        if (input is null)
        {
            return Math.Max(1, modify.Estimate.Rows);
        }

        return input.Actual is { WasExecuted: true } actual ? actual.TotalRows : input.Estimate.Rows;
    }
}
