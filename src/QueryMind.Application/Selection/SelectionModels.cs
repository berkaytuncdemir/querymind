using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;

namespace QueryMind.Application.Selection;

public enum SelectionAction
{
    Added,
    Removed,
    Swapped,
}

/// <summary>One decision of a selection algorithm, kept for explainability.</summary>
/// <param name="Step">1-based step number.</param>
/// <param name="Action">What happened.</param>
/// <param name="CandidateIndex">Candidate added (or removed).</param>
/// <param name="ReplacedCandidateIndex">For swaps, the candidate taken out.</param>
/// <param name="MarginalNetBenefit">Change of the objective caused by this step.</param>
/// <param name="NetBenefitAfter">Objective after the step.</param>
/// <param name="SizeBytesAfter">Storage used after the step.</param>
/// <param name="Phase">Algorithm phase that produced the step.</param>
public sealed record SelectionStep(
    int Step,
    SelectionAction Action,
    int CandidateIndex,
    int? ReplacedCandidateIndex,
    double MarginalNetBenefit,
    double NetBenefitAfter,
    long SizeBytesAfter,
    string Phase);

/// <summary>Input of a selection algorithm.</summary>
public sealed class IndexSelectionProblem
{
    public IndexSelectionProblem(WorkloadCostModel model, long storageBudgetBytes)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        if (storageBudgetBytes < 0)
        {
            throw new DomainException("Storage budget must not be negative.");
        }

        StorageBudgetBytes = storageBudgetBytes;
        _conflicts = BuildSubsumptionConflicts(model.Candidates);
    }

    private readonly HashSet<int>[] _conflicts;

    public WorkloadCostModel Model { get; }

    public long StorageBudgetBytes { get; }

    /// <summary>
    /// True when <paramref name="candidate"/> subsumes, or is subsumed by, an index in <paramref name="selected"/>.
    /// Admissible configurations never contain such a pair (index subsumption rule).
    /// </summary>
    public bool ConflictsWith(int candidate, IEnumerable<int> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        HashSet<int> conflicts = _conflicts[candidate];
        return conflicts.Count > 0 && selected.Any(s => s != candidate && conflicts.Contains(s));
    }

    /// <summary>The first index in <paramref name="selected"/> that subsumes <paramref name="candidate"/>, if any.</summary>
    public int? SubsumedBy(int candidate, IEnumerable<int> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        IndexCandidate index = Model.Candidates[candidate].Candidate;
        foreach (int s in selected)
        {
            if (s != candidate && Model.Candidates[s].Candidate.Subsumes(index))
            {
                return s;
            }
        }

        return null;
    }

    /// <summary>
    /// Makes a configuration admissible: while it contains a subsuming pair, drops whichever of the two indexes
    /// costs the objective less to lose (usually the narrower one). Returns the indexes removed, in order.
    /// </summary>
    public IReadOnlyList<int> ResolveSubsumption(List<int> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var removed = new List<int>();
        while (FindConflict(selected) is var (a, b))
        {
            double withoutA = Model.Evaluate(selected.Where(i => i != a)).NetBenefit;
            double withoutB = Model.Evaluate(selected.Where(i => i != b)).NetBenefit;
            int drop = withoutA > withoutB ? a : b;
            selected.Remove(drop);
            removed.Add(drop);
        }

        return removed;
    }

    private (int, int)? FindConflict(List<int> selected)
    {
        for (int i = 0; i < selected.Count; i++)
        {
            for (int j = i + 1; j < selected.Count; j++)
            {
                if (_conflicts[selected[i]].Contains(selected[j]))
                {
                    return (selected[i], selected[j]);
                }
            }
        }

        return null;
    }

    private static HashSet<int>[] BuildSubsumptionConflicts(IReadOnlyList<CandidateProfile> candidates)
    {
        var conflicts = new HashSet<int>[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            conflicts[i] = [];
        }

        foreach (IGrouping<RelationName, CandidateProfile> table in candidates.GroupBy(c => c.Candidate.Relation))
        {
            List<CandidateProfile> group = table.ToList();
            foreach (CandidateProfile a in group)
            {
                foreach (CandidateProfile b in group)
                {
                    if (a.Index != b.Index && a.Candidate.Subsumes(b.Candidate))
                    {
                        conflicts[a.Index].Add(b.Index);
                        conflicts[b.Index].Add(a.Index);
                    }
                }
            }
        }

        return conflicts;
    }
}

/// <summary>Output of one selection algorithm.</summary>
public sealed record SelectionResult(string Strategy, ConfigurationEvaluation Evaluation, IReadOnlyList<SelectionStep> Steps);

/// <summary>A strategy that picks an index configuration under a storage budget.</summary>
public interface IIndexSelectionStrategy
{
    string Name { get; }

    SelectionResult Solve(IndexSelectionProblem problem);
}
