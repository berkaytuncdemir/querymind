using QueryMind.Application.Costing;
using QueryMind.Application.Selection;
using QueryMind.Application.Tests.Support;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Tests;

public sealed class SelectionTests
{
    private const long Page = SyntheticModel.PageSize;

    private static double BruteForceOptimum(IReadOnlyList<(long Pages, double Value)> items, long budgetPages)
    {
        double best = 0;
        for (int mask = 0; mask < 1 << items.Count; mask++)
        {
            long pages = 0;
            double value = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if ((mask & (1 << i)) != 0)
                {
                    pages += items[i].Pages;
                    value += items[i].Value;
                }
            }

            if (pages <= budgetPages && value > best)
            {
                best = value;
            }
        }

        return best;
    }

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        for (int seed = 1; seed <= 25; seed++)
        {
            data.Add(seed);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Knapsack_is_optimal_on_additive_instances(int seed)
    {
        List<(long Pages, double Value)> items = SyntheticModel.RandomItems(seed, 12);
        long budgetPages = items.Sum(i => i.Pages) / 3;
        var problem = new IndexSelectionProblem(SyntheticModel.Additive(items), budgetPages * Page);

        SelectionResult result = new KnapsackIndexSelector(resolution: (int)budgetPages).Solve(problem);

        Assert.Equal(BruteForceOptimum(items, budgetPages), result.Evaluation.NetBenefit, 6);
        Assert.True(result.Evaluation.SizeBytes <= problem.StorageBudgetBytes);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Greedy_is_a_half_approximation_and_respects_budget(int seed)
    {
        List<(long Pages, double Value)> items = SyntheticModel.RandomItems(seed, 12);
        long budgetPages = items.Sum(i => i.Pages) / 3;
        var problem = new IndexSelectionProblem(SyntheticModel.Additive(items), budgetPages * Page);

        SelectionResult result = new GreedyIndexSelector().Solve(problem);

        Assert.True(result.Evaluation.NetBenefit >= 0.5 * BruteForceOptimum(items, budgetPages) - 1e-6);
        Assert.True(result.Evaluation.SizeBytes <= problem.StorageBudgetBytes);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Engine_with_local_search_reaches_optimum_on_small_additive_instances(int seed)
    {
        List<(long Pages, double Value)> items = SyntheticModel.RandomItems(seed, 10);
        long budgetPages = items.Sum(i => i.Pages) / 2;
        var problem = new IndexSelectionProblem(SyntheticModel.Additive(items), budgetPages * Page);
        var engine = new IndexSelectionEngine(new IIndexSelectionStrategy[] { new GreedyIndexSelector(), new KnapsackIndexSelector((int)budgetPages) }, new LocalSearchRefiner());

        IndexSelectionOutcome outcome = engine.Run(problem);

        Assert.Equal(BruteForceOptimum(items, budgetPages), outcome.Best.Evaluation.NetBenefit, 6);
        Assert.Equal(2, outcome.Alternatives.Count);
        Assert.Equal(problem.StorageBudgetBytes, outcome.StorageBudgetBytes);
    }

    [Fact]
    public void Greedy_falls_back_to_best_single_candidate()
    {
        WorkloadCostModel model = SyntheticModel.Additive(new (long, double)[] { (10, 100), (1, 11) });
        var problem = new IndexSelectionProblem(model, 10 * Page);

        SelectionResult result = new GreedyIndexSelector().Solve(problem);

        Assert.Equal(new[] { 0 }, result.Evaluation.Selected);
        Assert.Equal(100, result.Evaluation.NetBenefit, 6);
        Assert.Equal("best-single-fallback", Assert.Single(result.Steps).Phase);
    }

    [Fact]
    public void Substitute_indexes_are_not_double_counted()
    {
        var builder = new SyntheticModel();
        int wide = builder.AddCandidate(2, insertCost: 20);
        int narrow = builder.AddCandidate(1, insertCost: 20);
        builder.AddAccess("q", 1000, (wide, 100), (narrow, 90));
        builder.AddWrite("ins", StatementKind.Insert, 1);
        WorkloadCostModel model = builder.Build();

        Assert.Equal(100, model.Evaluate(new[] { wide, narrow }).ReadGain, 6);
        Assert.Equal(60, model.Evaluate(new[] { wide, narrow }).NetBenefit, 6);

        SelectionResult greedy = new GreedyIndexSelector().Solve(new IndexSelectionProblem(model, 100 * Page));
        Assert.Equal(new[] { wide }, greedy.Evaluation.Selected);
        Assert.Equal(80, greedy.Evaluation.NetBenefit, 6);
    }

    [Fact]
    public void Read_gain_is_capped_by_query_baseline()
    {
        var builder = new SyntheticModel();
        int a = builder.AddCandidate(1);
        int b = builder.AddCandidate(1);
        builder.AddAccess("q", 50, (a, 40)).AddAccess("q", 50, (b, 40));
        WorkloadCostModel model = builder.Build();

        ConfigurationEvaluation evaluation = model.Evaluate(new[] { a, b });

        Assert.Equal(80, evaluation.ReadGain, 6);
        QueryEffect effect = Assert.Single(evaluation.Queries);
        Assert.Equal(20, effect.NewCost, 6);
        Assert.Equal(80, effect.ImprovementPercent, 6);
    }

    [Fact]
    public void Write_penalty_turns_read_benefit_negative_and_selection_skips_it()
    {
        var builder = new SyntheticModel();
        int hot = builder.AddCandidate(1, insertCost: 2, "actor_id");
        builder.AddAccess("lookup", 1000, (hot, 500));
        builder.AddWrite("insert", StatementKind.Insert, frequency: 1000);
        WorkloadCostModel model = builder.Build();

        ConfigurationEvaluation alone = model.Evaluate(new[] { hot });
        Assert.Equal(500, alone.ReadGain, 6);
        Assert.Equal(2000, alone.WritePenalty, 6);
        Assert.True(alone.NetBenefit < 0);

        var problem = new IndexSelectionProblem(model, 100 * Page);
        Assert.Empty(new GreedyIndexSelector().Solve(problem).Evaluation.Selected);
        Assert.Empty(new KnapsackIndexSelector().Solve(problem).Evaluation.Selected);
    }

    [Fact]
    public void Hot_breaking_penalty_is_super_additive()
    {
        var builder = new SyntheticModel();
        int onStatus = builder.AddCandidate(1, insertCost: 2, "status");
        int onCustomer = builder.AddCandidate(1, insertCost: 2, "customer_id");
        var pkey = new MaintainedIndex(new IndexMaintenanceCost(1, 0), new[] { "id" });
        builder.AddWrite("update", StatementKind.Update, frequency: 1, updatedColumns: new[] { "status" }, pkey);
        WorkloadCostModel model = builder.Build();

        double status = model.Evaluate(new[] { onStatus }).WritePenalty;
        double customer = model.Evaluate(new[] { onCustomer }).WritePenalty;
        double both = model.Evaluate(new[] { onStatus, onCustomer }).WritePenalty;

        Assert.Equal((1 + 2) - 0.1, status, 6);
        Assert.Equal(0.1 * 2, customer, 6);
        Assert.Equal((1 + 2 + 2) - 0.1, both, 6);
        Assert.True(both > status + customer);
    }

    [Fact]
    public void Local_search_removes_harmful_indexes_and_swaps_for_better_ones()
    {
        var builder = new SyntheticModel();
        int good = builder.AddCandidate(5);
        int better = builder.AddCandidate(5);
        int harmful = builder.AddCandidate(1, insertCost: 50, "x");
        builder.AddAccess("q1", 1000, (good, 50)).AddAccess("q2", 1000, (better, 60)).AddAccess("q3", 1000, (harmful, 10));
        builder.AddWrite("ins", StatementKind.Insert, 1);
        WorkloadCostModel model = builder.Build();
        var problem = new IndexSelectionProblem(model, 6 * Page);
        var start = new SelectionResult("manual", model.Evaluate(new[] { good, harmful }), Array.Empty<SelectionStep>());

        SelectionResult refined = new LocalSearchRefiner().Refine(problem, start);

        Assert.Equal(new[] { better }, refined.Evaluation.Selected);
        Assert.Equal(new[] { SelectionAction.Removed, SelectionAction.Swapped }, refined.Steps.Select(s => s.Action));
        Assert.Equal(60, refined.Evaluation.NetBenefit, 6);
        Assert.Equal("manual", refined.Strategy);
    }

    [Fact]
    public void Zero_budget_selects_nothing()
    {
        WorkloadCostModel model = SyntheticModel.Additive(new (long, double)[] { (1, 10) });
        var engine = new IndexSelectionEngine(new IIndexSelectionStrategy[] { new GreedyIndexSelector(), new KnapsackIndexSelector() }, new LocalSearchRefiner());

        IndexSelectionOutcome outcome = engine.Run(new IndexSelectionProblem(model, 0));

        Assert.Empty(outcome.Best.Evaluation.Selected);
        Assert.Equal(0, outcome.Best.Evaluation.NetBenefit);
    }

    [Fact]
    public void Knapsack_dp_reconstructs_optimal_items()
    {
        var items = new List<(int, int, double)> { (0, 1, 1), (1, 3, 4), (2, 4, 5), (3, 5, 7) };

        List<int> chosen = KnapsackIndexSelector.SolveKnapsack(items, 7);

        Assert.Equal(new[] { 1, 2 }, chosen);
    }

    [Fact]
    public void Model_rejects_unknown_candidates_and_invalid_inputs()
    {
        WorkloadCostModel model = SyntheticModel.Additive(new (long, double)[] { (1, 10) });

        Assert.Throws<ArgumentOutOfRangeException>(() => model.Evaluate(new[] { 5 }));
        Assert.Throws<QueryMind.Domain.Common.DomainException>(() => new IndexSelectionProblem(model, -1));
        Assert.Throws<QueryMind.Domain.Common.DomainException>(() => new KnapsackIndexSelector(0));
        Assert.Throws<ArgumentException>(() => new IndexSelectionEngine(Array.Empty<IIndexSelectionStrategy>(), new LocalSearchRefiner()));
    }

    /// <summary>
    /// (a, b) subsumes (a). The narrow index is marginally cheaper for q1, so without the subsumption rule the
    /// objective would pick both (150.5 &gt; 150) and pay twice for storage and writes.
    /// </summary>
    private static (IndexSelectionProblem Problem, int Wide, int Narrow) SubsumptionProblem()
    {
        var builder = new SyntheticModel();
        int wide = builder.AddCandidate(3, insertCost: 0, "a", "b");
        int narrow = builder.AddCandidate(2, insertCost: 0, "a");
        builder.AddAccess("q1", 1000, (wide, 100), (narrow, 100.5)).AddAccess("q2", 1000, (wide, 50));
        WorkloadCostModel model = builder.Build();
        Assert.Equal(150.5, model.Evaluate(new[] { wide, narrow }).NetBenefit, 6);
        return (new IndexSelectionProblem(model, 100 * Page), wide, narrow);
    }

    [Fact]
    public void Problem_reports_subsumption_conflicts_in_both_directions()
    {
        (IndexSelectionProblem problem, int wide, int narrow) = SubsumptionProblem();

        Assert.True(problem.ConflictsWith(narrow, new[] { wide }));
        Assert.True(problem.ConflictsWith(wide, new[] { narrow }));
        Assert.False(problem.ConflictsWith(wide, new[] { wide }));
        Assert.Equal(wide, problem.SubsumedBy(narrow, new[] { wide }));
        Assert.Null(problem.SubsumedBy(wide, new[] { narrow }));
    }

    [Fact]
    public void Every_strategy_selects_the_subsuming_index_alone()
    {
        (IndexSelectionProblem problem, int wide, _) = SubsumptionProblem();

        Assert.Equal(new[] { wide }, new GreedyIndexSelector().Solve(problem).Evaluation.Selected);
        Assert.Equal(new[] { wide }, new KnapsackIndexSelector().Solve(problem).Evaluation.Selected);
        IndexSelectionOutcome outcome = new IndexSelectionEngine(new IIndexSelectionStrategy[] { new GreedyIndexSelector(), new KnapsackIndexSelector() }, new LocalSearchRefiner()).Run(problem);
        Assert.All(outcome.Alternatives, a => Assert.Equal(new[] { wide }, a.Evaluation.Selected));
        Assert.Equal(150, outcome.Best.Evaluation.NetBenefit, 6);
    }

    [Fact]
    public void Local_search_repairs_a_start_that_holds_a_subsumed_pair()
    {
        (IndexSelectionProblem problem, int wide, int narrow) = SubsumptionProblem();
        var start = new SelectionResult("manual", problem.Model.Evaluate(new[] { wide, narrow }), Array.Empty<SelectionStep>());

        SelectionResult refined = new LocalSearchRefiner().Refine(problem, start);

        Assert.Equal(new[] { wide }, refined.Evaluation.Selected);
        SelectionStep step = Assert.Single(refined.Steps);
        Assert.Equal((SelectionAction.Removed, narrow, "subsumption"), (step.Action, step.CandidateIndex, step.Phase));
    }

    [Fact]
    public void Resolution_keeps_the_narrow_index_when_the_wide_one_is_worth_less()
    {
        var builder = new SyntheticModel();
        int wide = builder.AddCandidate(3, insertCost: 0, "a", "b");
        int narrow = builder.AddCandidate(2, insertCost: 0, "a");
        builder.AddAccess("q1", 1000, (wide, 10), (narrow, 90));
        var problem = new IndexSelectionProblem(builder.Build(), 100 * Page);
        var selected = new List<int> { wide, narrow };

        Assert.Equal(new[] { wide }, problem.ResolveSubsumption(selected));
        Assert.Equal(new[] { narrow }, selected);
    }
}
