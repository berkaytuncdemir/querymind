using QueryMind.Domain.Analysis;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Statistics;

namespace QueryMind.Application.Costing;

/// <summary>Access path the what-if model would choose for a scan given one hypothetical index.</summary>
public enum AccessPath
{
    /// <summary>The index does not help; the current plan is kept.</summary>
    Unchanged,
    IndexScan,
    IndexOnlyScan,

    /// <summary>Index scan that also returns rows in the requested order, removing a Sort.</summary>
    OrderedIndexScan,

    /// <summary>Nested loop with the index probed once per outer row.</summary>
    ParameterizedLookup,
}

/// <summary>What-if cost of one scan access under one hypothetical index. Costs cover all loops of one execution.</summary>
public sealed record AccessCostEstimate(
    AccessPath Path,
    double BaselineCost,
    double NewCost,
    double Selectivity,
    int MatchedKeyColumns)
{
    public double Benefit => Math.Max(0, BaselineCost - NewCost);

    public static AccessCostEstimate Unchanged(double baseline) => new(AccessPath.Unchanged, baseline, baseline, 1, 0);
}

/// <summary>
/// Answers "what would this scan cost if this index existed?". Phase 1 ships an analytical implementation of
/// PostgreSQL's cost model; a HypoPG-backed implementation plugs in behind the same contract.
/// </summary>
public interface IWhatIfCostEstimator
{
    AccessCostEstimate Estimate(ScanAccess access, IndexCandidate candidate, TableStatistics table);
}
