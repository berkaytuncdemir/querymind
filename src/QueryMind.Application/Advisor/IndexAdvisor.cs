using QueryMind.Application.Analysis;
using QueryMind.Application.Indexing;
using QueryMind.Application.Plans;
using QueryMind.Application.Selection;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Advisor;

public sealed record AdvisorOptions
{
    public AdvisorOptions(long storageBudgetBytes)
    {
        if (storageBudgetBytes < 0)
        {
            throw new DomainException("Storage budget must not be negative.");
        }

        StorageBudgetBytes = storageBudgetBytes;
    }

    public long StorageBudgetBytes { get; }

    public const double MaxWritePenaltyWeight = 10;

    /// <summary>
    /// How strongly write amplification counts against an index: 1 uses the modelled maintenance cost,
    /// 0 ignores writes, values above 1 make the advisor more write-averse.
    /// </summary>
    public double WritePenaltyWeight
    {
        get => _writePenaltyWeight;
        init
        {
            if (!double.IsFinite(value) || value is < 0 or > MaxWritePenaltyWeight)
            {
                throw new DomainException($"Write penalty weight must be between 0 and {MaxWritePenaltyWeight}.");
            }

            _writePenaltyWeight = value;
        }
    }

    private readonly double _writePenaltyWeight = 1.0;

    public CandidateGenerationOptions Candidates { get; init; } = CandidateGenerationOptions.Default;
}

/// <summary>Why a candidate ended up in (or out of) the recommended set.</summary>
public enum CandidateDecision
{
    Selected,

    /// <summary>On its own the write amplification it causes outweighs its read gain.</summary>
    RejectedWritePenalty,

    /// <summary>No workload access gets cheaper with this index.</summary>
    RejectedNoReadGain,

    /// <summary>Worth building, but it does not fit into the remaining storage budget.</summary>
    RejectedBudget,

    /// <summary>
    /// Worth building alone, but the selected indexes already capture its benefit, typically because a selected
    /// index subsumes it (see <see cref="CandidateScore.SubsumedBy"/>).
    /// </summary>
    RejectedRedundant,
}

/// <summary>Stand-alone value of a candidate (as if it were the only new index).</summary>
public sealed record CandidateScore(CandidateProfile Profile, double ReadGain, double WritePenalty, bool Selected)
{
    public CandidateDecision Decision { get; init; } = Selected ? CandidateDecision.Selected : CandidateDecision.RejectedRedundant;

    /// <summary>The selected index that subsumes this candidate (keys as a prefix, all stored columns covered), if any.</summary>
    public IndexCandidate? SubsumedBy { get; init; }

    public double NetBenefit => ReadGain - WritePenalty;

    /// <summary>Net benefit per MiB of index: the density the greedy selector ranks by.</summary>
    public double NetBenefitPerMegabyte => NetBenefit / Math.Max(1.0 / 1024, Profile.SizeBytes / (1024.0 * 1024.0));
}

/// <summary>A recommended index with ready-to-run SQL.</summary>
public sealed record IndexRecommendation(
    IndexCandidate Candidate,
    long EstimatedSizeBytes,
    double MarginalNetBenefit,
    IReadOnlyList<string> SourceQueryIds,
    CandidateOrigin Origins)
{
    public string CreateIndexSql => Candidate.ToCreateIndexSql(concurrently: true);

    public string HypotheticalIndexSql => Candidate.ToHypotheticalIndexSql();
}

public sealed record IndexAdvisorReport(
    double BaselineWorkloadCost,
    double ReadGain,
    double WritePenalty,
    IReadOnlyList<IndexRecommendation> Recommendations,
    IReadOnlyList<CandidateScore> CandidateScores,
    IndexSelectionOutcome Selection,
    IReadOnlyList<QueryEffect> QueryEffects,
    IReadOnlyList<SkippedCandidate> SkippedCandidates,
    IReadOnlyList<PlanFinding> Findings,
    IReadOnlyList<ScanAccess> Accesses)
{
    public double NetBenefit => ReadGain - WritePenalty;

    public double OptimizedWorkloadCost => Math.Max(0, BaselineWorkloadCost - NetBenefit);

    public double ImprovementPercent => BaselineWorkloadCost > 0 ? NetBenefit / BaselineWorkloadCost * 100 : 0;
}

/// <summary>
/// End-to-end workload-aware index advisor: plan analysis → candidate generation → what-if costing →
/// write-penalised, budget-constrained selection → explainable report.
/// </summary>
public sealed class IndexAdvisor
{
    private readonly ScanAccessExtractor _extractor;
    private readonly IndexCandidateGenerator _generator;
    private readonly WorkloadCostModelBuilder _modelBuilder;
    private readonly IndexSelectionEngine _engine;
    private readonly PlanBottleneckDetector _detector;

    public IndexAdvisor(
        ScanAccessExtractor extractor,
        IndexCandidateGenerator generator,
        WorkloadCostModelBuilder modelBuilder,
        IndexSelectionEngine engine,
        PlanBottleneckDetector detector)
    {
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        _modelBuilder = modelBuilder ?? throw new ArgumentNullException(nameof(modelBuilder));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
    }

    internal static CandidateDecision Decide(bool selected, ConfigurationEvaluation alone, bool exceedsRemainingBudget, bool subsumedBySelected = false)
    {
        if (selected)
        {
            return CandidateDecision.Selected;
        }

        if (alone.ReadGain <= 0)
        {
            return CandidateDecision.RejectedNoReadGain;
        }

        if (alone.NetBenefit <= 0)
        {
            return CandidateDecision.RejectedWritePenalty;
        }

        if (subsumedBySelected)
        {
            return CandidateDecision.RejectedRedundant;
        }

        return exceedsRemainingBudget ? CandidateDecision.RejectedBudget : CandidateDecision.RejectedRedundant;
    }

    public IndexAdvisorReport Recommend(Workload workload, StatisticsCatalog statistics, AdvisorOptions options)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(options);

        var accesses = new List<ScanAccess>();
        var findings = new List<PlanFinding>();
        foreach (WorkloadQuery query in workload.Queries)
        {
            if (query.Plan is null)
            {
                continue;
            }

            accesses.AddRange(_extractor.Extract(query.Id, query.Plan));
            findings.AddRange(_detector.Analyze(query.Plan, query.Id));
        }

        CandidateGenerationResult generated = _generator.Generate(accesses, statistics, options.Candidates);
        WorkloadCostModel model = _modelBuilder.Build(workload, accesses, generated.Candidates, statistics, options.WritePenaltyWeight);
        var problem = new IndexSelectionProblem(model, options.StorageBudgetBytes);
        IndexSelectionOutcome outcome = _engine.Run(problem);
        ConfigurationEvaluation best = outcome.Best.Evaluation;
        var selected = new HashSet<int>(best.Selected);

        List<CandidateScore> scores = model.Candidates
            .Select(c =>
            {
                ConfigurationEvaluation alone = model.Evaluate(new[] { c.Index });
                bool isSelected = selected.Contains(c.Index);
                int? subsumer = isSelected ? null : problem.SubsumedBy(c.Index, best.Selected);
                return new CandidateScore(c, alone.ReadGain, alone.WritePenalty, isSelected)
                {
                    Decision = Decide(isSelected, alone, best.SizeBytes + c.SizeBytes > options.StorageBudgetBytes, subsumer is not null),
                    SubsumedBy = subsumer is { } s ? model.Candidates[s].Candidate : null,
                };
            })
            .OrderByDescending(s => s.NetBenefit)
            .ThenBy(s => s.Profile.Candidate.CanonicalKey, StringComparer.Ordinal)
            .ToList();

        List<IndexRecommendation> recommendations = best.Selected
            .Select(index =>
            {
                CandidateProfile profile = model.Candidates[index];
                double without = model.Evaluate(best.Selected.Where(i => i != index)).NetBenefit;
                return new IndexRecommendation(profile.Candidate, profile.SizeBytes, best.NetBenefit - without, profile.SourceQueryIds, profile.Origins);
            })
            .OrderByDescending(r => r.MarginalNetBenefit)
            .ThenBy(r => r.Candidate.CanonicalKey, StringComparer.Ordinal)
            .ToList();

        return new IndexAdvisorReport(
            model.BaselineWorkloadCost,
            best.ReadGain,
            best.WritePenalty,
            recommendations,
            scores,
            outcome,
            best.Queries,
            generated.Skipped,
            findings,
            accesses);
    }
}
