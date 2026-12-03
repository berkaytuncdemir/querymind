namespace QueryMind.Application.Selection;

/// <summary>Result of running all strategies: the winning configuration and every alternative for comparison.</summary>
public sealed record IndexSelectionOutcome(SelectionResult Best, IReadOnlyList<SelectionResult> Alternatives, long StorageBudgetBytes);

/// <summary>Runs every registered strategy, refines each result with local search and keeps the best one.</summary>
public sealed class IndexSelectionEngine
{
    private readonly IReadOnlyList<IIndexSelectionStrategy> _strategies;
    private readonly LocalSearchRefiner _refiner;

    public IndexSelectionEngine(IEnumerable<IIndexSelectionStrategy> strategies, LocalSearchRefiner refiner)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        _strategies = strategies.ToList();
        _refiner = refiner ?? throw new ArgumentNullException(nameof(refiner));
        if (_strategies.Count == 0)
        {
            throw new ArgumentException("At least one selection strategy is required.", nameof(strategies));
        }
    }

    public IndexSelectionOutcome Run(IndexSelectionProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        List<SelectionResult> results = _strategies
            .Select(strategy => _refiner.Refine(problem, strategy.Solve(problem)))
            .ToList();

        SelectionResult best = results
            .OrderByDescending(r => Math.Round(r.Evaluation.NetBenefit, 6))
            .ThenBy(r => r.Evaluation.SizeBytes)
            .ThenBy(r => r.Strategy, StringComparer.Ordinal)
            .First();
        return new IndexSelectionOutcome(best, results, problem.StorageBudgetBytes);
    }
}
