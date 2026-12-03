namespace QueryMind.Application.Selection;

/// <summary>
/// Benefit-density greedy: repeatedly add the candidate with the highest marginal net benefit per byte
/// (re-evaluated against the current configuration, so substitutes and HOT interactions are respected)
/// until nothing positive fits. As in the classic knapsack 1/2-approximation, the result is compared with the
/// best single candidate, which protects against a large, very valuable index being crowded out by small ones.
/// A candidate that subsumes, or is subsumed by, an already selected index is never added.
/// </summary>
public sealed class GreedyIndexSelector : IIndexSelectionStrategy
{
    public const string StrategyName = "greedy-benefit-density";

    private const double Epsilon = 1e-9;

    public string Name => StrategyName;

    public SelectionResult Solve(IndexSelectionProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        WorkloadCostModel model = problem.Model;
        var selected = new List<int>();
        var steps = new List<SelectionStep>();
        ConfigurationEvaluation current = model.Evaluate(selected);

        while (true)
        {
            int bestIndex = -1;
            double bestRatio = double.NegativeInfinity;
            ConfigurationEvaluation? bestEvaluation = null;
            foreach (CandidateProfile candidate in model.Candidates)
            {
                if (selected.Contains(candidate.Index)
                    || current.SizeBytes + candidate.SizeBytes > problem.StorageBudgetBytes
                    || problem.ConflictsWith(candidate.Index, selected))
                {
                    continue;
                }

                ConfigurationEvaluation evaluation = model.Evaluate(selected.Append(candidate.Index));
                double marginal = evaluation.NetBenefit - current.NetBenefit;
                if (marginal <= Epsilon)
                {
                    continue;
                }

                double ratio = marginal / Math.Max(1, candidate.SizeBytes);
                if (ratio > bestRatio + Epsilon
                    || (Math.Abs(ratio - bestRatio) <= Epsilon && bestEvaluation is not null && evaluation.NetBenefit > bestEvaluation.NetBenefit))
                {
                    bestRatio = ratio;
                    bestIndex = candidate.Index;
                    bestEvaluation = evaluation;
                }
            }

            if (bestEvaluation is null)
            {
                break;
            }

            selected.Add(bestIndex);
            steps.Add(new SelectionStep(steps.Count + 1, SelectionAction.Added, bestIndex, null, bestEvaluation.NetBenefit - current.NetBenefit, bestEvaluation.NetBenefit, bestEvaluation.SizeBytes, "greedy"));
            current = bestEvaluation;
        }

        ConfigurationEvaluation? bestSingle = null;
        foreach (CandidateProfile candidate in model.Candidates)
        {
            if (candidate.SizeBytes > problem.StorageBudgetBytes)
            {
                continue;
            }

            ConfigurationEvaluation single = model.Evaluate(new[] { candidate.Index });
            if (single.NetBenefit > (bestSingle?.NetBenefit ?? Epsilon))
            {
                bestSingle = single;
            }
        }

        if (bestSingle is not null && bestSingle.NetBenefit > current.NetBenefit + Epsilon)
        {
            steps = new List<SelectionStep>
            {
                new(1, SelectionAction.Added, bestSingle.Selected[0], null, bestSingle.NetBenefit, bestSingle.NetBenefit, bestSingle.SizeBytes, "best-single-fallback"),
            };
            current = bestSingle;
        }

        return new SelectionResult(Name, current, steps);
    }
}
