using QueryMind.Application.Costing;
using QueryMind.Application.Indexing;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Selection;

/// <summary>A candidate index together with its estimated physical size.</summary>
public sealed record CandidateProfile(int Index, IndexCandidate Candidate, IndexSizeEstimate Size, CandidateOrigin Origins, IReadOnlyList<string> SourceQueryIds)
{
    public long SizeBytes => Size.SizeBytes;
}

/// <summary>What-if estimates of one scan for every candidate that improves it (sparse).</summary>
public sealed record AccessBenefitRow(ScanAccess Access, double Frequency, IReadOnlyDictionary<int, AccessCostEstimate> Estimates);

/// <summary>A write statement as seen by the maintenance model.</summary>
public sealed record WriteProfile(
    string QueryId,
    StatementKind Kind,
    RelationName Relation,
    double Frequency,
    double RowsPerExecution,
    IReadOnlyList<string>? UpdatedColumns,
    IReadOnlyCollection<MaintainedIndex> ExistingIndexes);

/// <summary>Per-execution cost of a statement before tuning.</summary>
public sealed record QueryBaseline(string QueryId, StatementKind Kind, double Frequency, double BaselineCost);

/// <summary>Effect of an index configuration on one statement, per execution.</summary>
public sealed record QueryEffect(string QueryId, StatementKind Kind, double Frequency, double BaselineCost, double ReadGain, double WritePenalty)
{
    public double NewCost => Math.Max(0, BaselineCost - ReadGain + WritePenalty);

    /// <summary>Positive when the statement gets cheaper.</summary>
    public double ImprovementPercent => BaselineCost > 0 ? (BaselineCost - NewCost) / BaselineCost * 100 : 0;
}

/// <summary>Frequency-weighted value of an index configuration.</summary>
public sealed record ConfigurationEvaluation(
    IReadOnlyList<int> Selected,
    double ReadGain,
    double WritePenalty,
    long SizeBytes,
    IReadOnlyList<QueryEffect> Queries)
{
    /// <summary>Objective maximised by the selectors: Σ f·ReadGain − Σ f·WritePenalty.</summary>
    public double NetBenefit => ReadGain - WritePenalty;
}

/// <summary>
/// The optimisation objective. For a configuration S:
/// <code>
///   Net(S) = Σ_q f_q · Σ_{a ∈ scans(q)} max_{i ∈ S} benefit(a, i)  −  Σ_w f_w · [ M_w(E ∪ S) − M_w(E) ]
/// </code>
/// where benefit is the what-if saving of the best index for each scan (indexes on the same scan are
/// substitutes, not additive) and M_w is the index maintenance cost of write statement w over existing
/// indexes E plus the new ones (HOT-aware, hence also non-additive).
/// </summary>
public sealed class WorkloadCostModel
{
    private const double Epsilon = 1e-9;

    private readonly IReadOnlyList<AccessBenefitRow> _accesses;
    private readonly IReadOnlyList<WriteProfile> _writes;
    private readonly IReadOnlyList<QueryBaseline> _baselines;
    private readonly IReadOnlyList<MaintainedIndex> _candidateMaintenance;
    private readonly WritePenaltyModel _writeModel;

    public WorkloadCostModel(
        IReadOnlyList<CandidateProfile> candidates,
        IReadOnlyList<AccessBenefitRow> accesses,
        IReadOnlyList<WriteProfile> writes,
        IReadOnlyList<QueryBaseline> baselines,
        IReadOnlyList<MaintainedIndex> candidateMaintenance,
        WritePenaltyModel writeModel,
        double writePenaltyWeight = 1.0)
    {
        if (!double.IsFinite(writePenaltyWeight) || writePenaltyWeight < 0)
        {
            throw new DomainException("Write penalty weight must be a non-negative number.");
        }

        WritePenaltyWeight = writePenaltyWeight;
        Candidates = candidates ?? throw new ArgumentNullException(nameof(candidates));
        _accesses = accesses ?? throw new ArgumentNullException(nameof(accesses));
        _writes = writes ?? throw new ArgumentNullException(nameof(writes));
        _baselines = baselines ?? throw new ArgumentNullException(nameof(baselines));
        _candidateMaintenance = candidateMaintenance ?? throw new ArgumentNullException(nameof(candidateMaintenance));
        _writeModel = writeModel ?? throw new ArgumentNullException(nameof(writeModel));
        if (candidateMaintenance.Count != candidates.Count)
        {
            throw new DomainException("Every candidate needs a maintenance cost.");
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Index != i)
            {
                throw new DomainException("Candidate profiles must be indexed 0..n-1 in order.");
            }
        }
    }

    public IReadOnlyList<CandidateProfile> Candidates { get; }

    /// <summary>Multiplier applied to the write amplification penalty (1 = modelled cost, 0 = ignore writes).</summary>
    public double WritePenaltyWeight { get; }

    public IReadOnlyList<AccessBenefitRow> Accesses => _accesses;

    public IReadOnlyList<WriteProfile> Writes => _writes;

    /// <summary>Frequency-weighted cost of the workload before tuning.</summary>
    public double BaselineWorkloadCost => _baselines.Sum(b => b.Frequency * b.BaselineCost);

    public ConfigurationEvaluation Evaluate(IEnumerable<int> configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        int[] selected = configuration.Distinct().OrderBy(i => i).ToArray();
        foreach (int index in selected)
        {
            if (index < 0 || index >= Candidates.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(configuration), $"Unknown candidate {index}.");
            }
        }

        var readByQuery = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (AccessBenefitRow row in _accesses)
        {
            double best = 0;
            foreach (int index in selected)
            {
                if (row.Estimates.TryGetValue(index, out AccessCostEstimate? estimate) && estimate.Benefit > best)
                {
                    best = estimate.Benefit;
                }
            }

            if (best > 0)
            {
                readByQuery[row.Access.QueryId] = readByQuery.GetValueOrDefault(row.Access.QueryId) + best;
            }
        }

        var writeByQuery = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (WriteProfile write in _writes)
        {
            List<MaintainedIndex> added = selected
                .Where(i => Candidates[i].Candidate.Relation.Equals(write.Relation))
                .Select(i => _candidateMaintenance[i])
                .ToList();
            if (added.Count == 0)
            {
                continue;
            }

            var all = new List<MaintainedIndex>(write.ExistingIndexes);
            all.AddRange(added);
            double before = _writeModel.StatementCost(write.Kind, write.RowsPerExecution, write.UpdatedColumns, write.ExistingIndexes);
            double after = _writeModel.StatementCost(write.Kind, write.RowsPerExecution, write.UpdatedColumns, all);
            writeByQuery[write.QueryId] = writeByQuery.GetValueOrDefault(write.QueryId) + (WritePenaltyWeight * Math.Max(0, after - before));
        }

        double readGain = 0;
        double writePenalty = 0;
        var effects = new List<QueryEffect>(_baselines.Count);
        foreach (QueryBaseline baseline in _baselines)
        {
            double gain = readByQuery.GetValueOrDefault(baseline.QueryId);
            if (baseline.BaselineCost > 0)
            {
                gain = Math.Min(gain, baseline.BaselineCost);
            }

            double penalty = writeByQuery.GetValueOrDefault(baseline.QueryId);
            readGain += baseline.Frequency * gain;
            writePenalty += baseline.Frequency * penalty;
            effects.Add(new QueryEffect(baseline.QueryId, baseline.Kind, baseline.Frequency, baseline.BaselineCost, gain, penalty));
        }

        long size = selected.Sum(i => Candidates[i].SizeBytes);
        return new ConfigurationEvaluation(selected, Clean(readGain), Clean(writePenalty), size, effects);
    }

    private static double Clean(double value) => Math.Abs(value) < Epsilon ? 0 : value;
}
