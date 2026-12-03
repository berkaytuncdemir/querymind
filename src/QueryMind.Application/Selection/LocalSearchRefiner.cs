namespace QueryMind.Application.Selection;

/// <summary>
/// Hill climbing on the true objective: drop indexes whose removal helps (e.g. a narrower index made
/// redundant by a wider one, or an index whose HOT-breaking penalty outweighs its gain), add any index that
/// still fits with positive marginal benefit, and try 1-for-1 swaps. Terminates at a local optimum.
/// A start configuration that violates the index subsumption rule is repaired first, and no move re-introduces a
/// subsuming pair.
/// </summary>
public sealed class LocalSearchRefiner
{
    private const double Epsilon = 1e-9;

    public LocalSearchRefiner(int maxIterations = 200)
    {
        MaxIterations = Math.Max(1, maxIterations);
    }

    public int MaxIterations { get; }

    public SelectionResult Refine(IndexSelectionProblem problem, SelectionResult start)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(start);
        WorkloadCostModel model = problem.Model;
        var steps = new List<SelectionStep>(start.Steps);
        var selected = new List<int>(start.Evaluation.Selected);
        ConfigurationEvaluation current = start.Evaluation;
        foreach (int dropped in problem.ResolveSubsumption(selected))
        {
            ConfigurationEvaluation after = model.Evaluate(selected);
            steps.Add(new SelectionStep(steps.Count + 1, SelectionAction.Removed, dropped, null, after.NetBenefit - current.NetBenefit, after.NetBenefit, after.SizeBytes, "subsumption"));
            current = after;
        }

        for (int iteration = 0; iteration < MaxIterations; iteration++)
        {
            (ConfigurationEvaluation Evaluation, SelectionAction Action, int Index, int? Replaced)? move =
                BestRemoval(model, selected, current)
                ?? BestAddition(problem, selected, current)
                ?? BestSwap(problem, selected, current);
            if (move is not { } m)
            {
                break;
            }

            switch (m.Action)
            {
                case SelectionAction.Removed:
                    selected.Remove(m.Index);
                    break;
                case SelectionAction.Added:
                    selected.Add(m.Index);
                    break;
                default:
                    selected.Remove(m.Replaced!.Value);
                    selected.Add(m.Index);
                    break;
            }

            steps.Add(new SelectionStep(steps.Count + 1, m.Action, m.Index, m.Replaced, m.Evaluation.NetBenefit - current.NetBenefit, m.Evaluation.NetBenefit, m.Evaluation.SizeBytes, "local-search"));
            current = m.Evaluation;
        }

        return start with { Evaluation = current, Steps = steps };
    }

    private static (ConfigurationEvaluation, SelectionAction, int, int?)? BestRemoval(WorkloadCostModel model, List<int> selected, ConfigurationEvaluation current)
    {
        (ConfigurationEvaluation, SelectionAction, int, int?)? best = null;
        double bestNet = current.NetBenefit + Epsilon;
        foreach (int index in selected)
        {
            ConfigurationEvaluation evaluation = model.Evaluate(selected.Where(i => i != index));
            if (evaluation.NetBenefit > bestNet)
            {
                bestNet = evaluation.NetBenefit;
                best = (evaluation, SelectionAction.Removed, index, null);
            }
        }

        return best;
    }

    private static (ConfigurationEvaluation, SelectionAction, int, int?)? BestAddition(IndexSelectionProblem problem, List<int> selected, ConfigurationEvaluation current)
    {
        (ConfigurationEvaluation, SelectionAction, int, int?)? best = null;
        double bestNet = current.NetBenefit + Epsilon;
        foreach (CandidateProfile candidate in problem.Model.Candidates)
        {
            if (selected.Contains(candidate.Index)
                || current.SizeBytes + candidate.SizeBytes > problem.StorageBudgetBytes
                || problem.ConflictsWith(candidate.Index, selected))
            {
                continue;
            }

            ConfigurationEvaluation evaluation = problem.Model.Evaluate(selected.Append(candidate.Index));
            if (evaluation.NetBenefit > bestNet)
            {
                bestNet = evaluation.NetBenefit;
                best = (evaluation, SelectionAction.Added, candidate.Index, null);
            }
        }

        return best;
    }

    private static (ConfigurationEvaluation, SelectionAction, int, int?)? BestSwap(IndexSelectionProblem problem, List<int> selected, ConfigurationEvaluation current)
    {
        (ConfigurationEvaluation, SelectionAction, int, int?)? best = null;
        double bestNet = current.NetBenefit + Epsilon;
        foreach (int outgoing in selected)
        {
            long sizeWithout = current.SizeBytes - problem.Model.Candidates[outgoing].SizeBytes;
            foreach (CandidateProfile incoming in problem.Model.Candidates)
            {
                if (selected.Contains(incoming.Index)
                    || sizeWithout + incoming.SizeBytes > problem.StorageBudgetBytes
                    || problem.ConflictsWith(incoming.Index, selected.Where(i => i != outgoing)))
                {
                    continue;
                }

                ConfigurationEvaluation evaluation = problem.Model.Evaluate(selected.Where(i => i != outgoing).Append(incoming.Index));
                if (evaluation.NetBenefit > bestNet)
                {
                    bestNet = evaluation.NetBenefit;
                    best = (evaluation, SelectionAction.Swapped, incoming.Index, outgoing);
                }
            }
        }

        return best;
    }
}
