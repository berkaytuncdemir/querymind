using QueryMind.Domain.Common;

namespace QueryMind.Application.Selection;

/// <summary>
/// 0/1 knapsack by dynamic programming. Item value is the stand-alone net benefit of a candidate
/// (read gain minus write penalty when it is the only new index), item weight its size discretised to
/// <c>budget / resolution</c> byte units (rounded up, so the budget is never exceeded). The DP is exact for that
/// additive relaxation; the chosen set is then re-scored with the true, interaction-aware objective and
/// polished by <see cref="LocalSearchRefiner"/> in the engine.
/// </summary>
public sealed class KnapsackIndexSelector : IIndexSelectionStrategy
{
    public const string StrategyName = "knapsack-dp";

    private const double Epsilon = 1e-9;

    public KnapsackIndexSelector(int resolution = 2048)
    {
        if (resolution is < 1 or > 1_000_000)
        {
            throw new DomainException("Knapsack resolution must be between 1 and 1,000,000.");
        }

        Resolution = resolution;
    }

    public int Resolution { get; }

    public string Name => StrategyName;

    public SelectionResult Solve(IndexSelectionProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        WorkloadCostModel model = problem.Model;
        long budget = problem.StorageBudgetBytes;
        long unit = Math.Max(1, (long)Math.Ceiling((double)budget / Resolution));
        int capacity = (int)Math.Min(Resolution, budget / unit);

        var items = new List<(int Index, int Weight, double Value)>();
        foreach (CandidateProfile candidate in model.Candidates)
        {
            if (candidate.SizeBytes > budget)
            {
                continue;
            }

            double value = model.Evaluate(new[] { candidate.Index }).NetBenefit;
            int weight = (int)Math.Max(1, (long)Math.Ceiling((double)candidate.SizeBytes / unit));
            if (value > Epsilon && weight <= capacity)
            {
                items.Add((candidate.Index, weight, value));
            }
        }

        // The additive relaxation cannot express "not both": a covering index and the narrower index it subsumes
        // are both valuable alone. The DP result is made admissible before it is scored.
        List<int> chosen = SolveKnapsack(items, capacity);
        problem.ResolveSubsumption(chosen);
        ConfigurationEvaluation evaluation = model.Evaluate(chosen);
        var steps = new List<SelectionStep>();
        var running = new List<int>();
        ConfigurationEvaluation previous = model.Evaluate(running);
        foreach (int index in chosen)
        {
            running.Add(index);
            ConfigurationEvaluation after = model.Evaluate(running);
            steps.Add(new SelectionStep(steps.Count + 1, SelectionAction.Added, index, null, after.NetBenefit - previous.NetBenefit, after.NetBenefit, after.SizeBytes, "knapsack"));
            previous = after;
        }

        return new SelectionResult(Name, evaluation, steps);
    }

    /// <summary>Classic O(n·W) 0/1 knapsack with item reconstruction. Returns chosen item indexes.</summary>
    internal static List<int> SolveKnapsack(IReadOnlyList<(int Index, int Weight, double Value)> items, int capacity)
    {
        ArgumentNullException.ThrowIfNull(items);
        var best = new double[capacity + 1];
        var keep = new bool[items.Count, capacity + 1];
        for (int i = 0; i < items.Count; i++)
        {
            (_, int weight, double value) = items[i];
            for (int w = capacity; w >= weight; w--)
            {
                double with = best[w - weight] + value;
                if (with > best[w] + Epsilon)
                {
                    best[w] = with;
                    keep[i, w] = true;
                }
            }
        }

        var chosen = new List<int>();
        int remaining = capacity;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (keep[i, remaining])
            {
                chosen.Add(items[i].Index);
                remaining -= items[i].Weight;
            }
        }

        chosen.Reverse();
        return chosen;
    }
}
