using QueryMind.Application.Costing;
using QueryMind.Application.Tests.Support;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Costing;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Tests;

public sealed class CostModelTests
{
    private readonly AnalyticalCostEstimator _estimator = new(PlannerCostParameters.Default);
    private readonly WritePenaltyModel _writes = new(PlannerCostParameters.Default, WriteCostParameters.Default);

    private static IndexCandidate Index(params string[] columns) => new(TestCatalog.Orders, columns.Select(c => new IndexKeyColumn(c)));

    private static ScanAccess Scan(
        IEnumerable<ColumnPredicate> predicates,
        double observedRows,
        double baseline = 23334,
        OrderRequirement? order = null,
        IReadOnlyList<JoinOpportunity>? joins = null,
        IReadOnlySet<string>? required = null,
        double loops = 1)
        => new("q", 0, TestCatalog.Orders, "orders", PlanOperatorKind.SeqScan, predicates.ToList(), baseline, loops, observedRows, order, joins, required);

    private static ColumnPredicate Eq(string column) => new(column, PredicateKind.Equality, "=");

    [Fact]
    public void Selective_equality_index_beats_sequential_scan()
    {
        AccessCostEstimate estimate = _estimator.Estimate(Scan(new[] { Eq("customer_id") }, 10), Index("customer_id"), TestCatalog.OrdersTable());

        Assert.Equal(AccessPath.IndexScan, estimate.Path);
        Assert.InRange(estimate.NewCost, 1, 100);
        Assert.True(estimate.Benefit > 23000);
        Assert.Equal(1, estimate.MatchedKeyColumns);
    }

    [Fact]
    public void Unselective_predicate_gets_no_benefit()
    {
        // status has 5 distinct values: 20% of a randomly ordered table is cheaper to read sequentially.
        AccessCostEstimate estimate = _estimator.Estimate(Scan(new[] { Eq("status") }, 200_000), Index("status"), TestCatalog.OrdersTable());

        Assert.Equal(AccessPath.Unchanged, estimate.Path);
        Assert.Equal(0, estimate.Benefit);
    }

    [Fact]
    public void Index_on_unrelated_column_is_not_used()
    {
        AccessCostEstimate estimate = _estimator.Estimate(Scan(new[] { Eq("customer_id") }, 10), Index("total"), TestCatalog.OrdersTable());

        Assert.Equal(AccessPath.Unchanged, estimate.Path);
    }

    [Fact]
    public void Composite_index_stops_matching_after_range_column()
    {
        ScanAccess access = Scan(new[] { new ColumnPredicate("created_at", PredicateKind.Range, ">"), Eq("customer_id") }, 3);

        AccessCostEstimate rangeFirst = _estimator.Estimate(access, Index("created_at", "customer_id"), TestCatalog.OrdersTable());
        AccessCostEstimate equalityFirst = _estimator.Estimate(access, Index("customer_id", "created_at"), TestCatalog.OrdersTable());

        Assert.Equal(1, rangeFirst.MatchedKeyColumns);
        Assert.Equal(2, equalityFirst.MatchedKeyColumns);
        Assert.True(equalityFirst.Benefit > rangeFirst.Benefit);
    }

    [Fact]
    public void Correlated_column_makes_range_scans_cheaper()
    {
        ScanAccess access = Scan(new[] { new ColumnPredicate("created_at", PredicateKind.Range, ">"), new ColumnPredicate("created_at", PredicateKind.Range, "<") }, 5000);
        TableStatistics correlated = TestCatalog.OrdersTable();
        var uncorrelated = new TableStatistics(
            TestCatalog.Orders,
            correlated.RowCount,
            correlated.PageCount,
            correlated.Columns.Select(c => c.Name == "created_at" ? new ColumnStatistics("created_at", 8, -1, 0, 0) : c));

        AccessCostEstimate withCorrelation = _estimator.Estimate(access, Index("created_at"), correlated);
        AccessCostEstimate withoutCorrelation = _estimator.Estimate(access, Index("created_at"), uncorrelated);

        Assert.True(withCorrelation.NewCost < withoutCorrelation.NewCost);
        Assert.Equal(0.005, withCorrelation.Selectivity, 6);
    }

    [Fact]
    public void Covering_index_is_cheaper_when_pages_are_all_visible()
    {
        var required = new HashSet<string> { "customer_id", "total" };
        ScanAccess access = Scan(new[] { Eq("customer_id") }, 10, required: required);
        TableStatistics table = TestCatalog.OrdersTable(allVisible: 0.95);
        var covering = new IndexCandidate(TestCatalog.Orders, new[] { new IndexKeyColumn("customer_id") }, new[] { "total" });

        AccessCostEstimate plain = _estimator.Estimate(access, Index("customer_id"), table);
        AccessCostEstimate indexOnly = _estimator.Estimate(access, covering, table);

        Assert.Equal(AccessPath.IndexOnlyScan, indexOnly.Path);
        Assert.True(indexOnly.NewCost < plain.NewCost);
    }

    [Fact]
    public void Ordered_index_removes_sort_and_exploits_limit()
    {
        var order = new OrderRequirement(new[] { new OrderKey("created_at", SortDirection.Descending) }, 525.5, 20, 1);
        ScanAccess access = Scan(new[] { Eq("status") }, 49_870, baseline: 20834, order: order);

        AccessCostEstimate composite = _estimator.Estimate(access, new IndexCandidate(TestCatalog.Orders, new[] { new IndexKeyColumn("status"), new IndexKeyColumn("created_at", SortDirection.Descending) }), TestCatalog.OrdersTable());
        AccessCostEstimate backwards = _estimator.Estimate(access, Index("created_at"), TestCatalog.OrdersTable());
        AccessCostEstimate wrongOrder = _estimator.Estimate(access, Index("status", "total"), TestCatalog.OrdersTable());

        Assert.Equal(AccessPath.OrderedIndexScan, composite.Path);
        Assert.Equal(20834 + 525.5, composite.BaselineCost, 6);
        Assert.True(composite.NewCost < 100);
        Assert.Equal(AccessPath.OrderedIndexScan, backwards.Path);
        Assert.True(backwards.NewCost < 1000);
        Assert.NotEqual(AccessPath.OrderedIndexScan, wrongOrder.Path);
    }

    [Fact]
    public void Provides_order_requires_uniform_direction()
    {
        var equality = new HashSet<string>(StringComparer.Ordinal) { "status" };
        var mixedIndex = new IndexCandidate(TestCatalog.Orders, new[] { new IndexKeyColumn("created_at"), new IndexKeyColumn("total", SortDirection.Descending) });
        OrderKey[] mixed = { new("created_at", SortDirection.Descending), new("total", SortDirection.Ascending) };
        OrderKey[] same = { new("created_at", SortDirection.Descending), new("total", SortDirection.Descending) };

        Assert.True(AnalyticalCostEstimator.ProvidesOrder(mixedIndex, new HashSet<string>(), mixed));
        Assert.False(AnalyticalCostEstimator.ProvidesOrder(mixedIndex, new HashSet<string>(), same));
        Assert.True(AnalyticalCostEstimator.ProvidesOrder(Index("status", "created_at"), equality, new[] { new OrderKey("created_at", SortDirection.Ascending) }));
        Assert.False(AnalyticalCostEstimator.ProvidesOrder(Index("status", "created_at"), new HashSet<string>(), new[] { new OrderKey("created_at", SortDirection.Ascending) }));
    }

    [Fact]
    public void Join_key_index_enables_parameterised_lookups_only_for_few_outer_rows()
    {
        ScanAccess few = Scan(Array.Empty<ColumnPredicate>(), 1_000_000, baseline: 18334, joins: new[] { new JoinOpportunity("customer_id", TestCatalog.Customers, 51, 18334, 0) });
        ScanAccess many = Scan(Array.Empty<ColumnPredicate>(), 1_000_000, baseline: 18334, joins: new[] { new JoinOpportunity("customer_id", TestCatalog.Customers, 50_000, 18334, 0) });

        AccessCostEstimate fewLookups = _estimator.Estimate(few, Index("customer_id"), TestCatalog.OrdersTable());
        AccessCostEstimate manyLookups = _estimator.Estimate(many, Index("customer_id"), TestCatalog.OrdersTable());

        Assert.Equal(AccessPath.ParameterizedLookup, fewLookups.Path);
        Assert.True(fewLookups.Benefit > 15000);
        Assert.Equal(AccessPath.Unchanged, manyLookups.Path);
    }

    [Fact]
    public void Mackert_lohman_never_exceeds_table_pages_when_cached()
    {
        Assert.Equal(1000, _estimator.IndexPagesFetched(1_000_000, 1000, 10));
        Assert.Equal(1, _estimator.IndexPagesFetched(1, 1000, 10));
        Assert.True(_estimator.IndexPagesFetched(500, 1000, 10) < 500);
    }

    [Fact]
    public void Selectivity_defaults_follow_postgres()
    {
        TableStatistics table = TestCatalog.OrdersTable();

        Assert.Equal(1e-5, AnalyticalCostEstimator.PredicateSelectivity(new[] { Eq("customer_id") }, table, 1_000_000), 10);
        Assert.Equal(3e-5, AnalyticalCostEstimator.PredicateSelectivity(new[] { new ColumnPredicate("customer_id", PredicateKind.InList, "= ANY", 3) }, table, 1_000_000), 10);
        Assert.Equal(1.0 / 3, AnalyticalCostEstimator.PredicateSelectivity(new[] { new ColumnPredicate("total", PredicateKind.Range, ">") }, table, 1_000_000), 10);
        Assert.Equal(0.005, AnalyticalCostEstimator.PredicateSelectivity(new[] { new ColumnPredicate("total", PredicateKind.IsNull, "IS NULL") }, table, 1_000_000), 10);
        Assert.Equal(1.0 / 200, AnalyticalCostEstimator.PredicateSelectivity(new[] { Eq("unknown") }, table, 1_000_000), 10);
    }

    [Fact]
    public void Random_keys_cost_more_to_maintain_than_monotonic_keys()
    {
        TableStatistics table = TestCatalog.OrdersTable();

        IndexMaintenanceCost random = _writes.MaintenanceCost(Index("customer_id"), table);
        IndexMaintenanceCost monotonic = _writes.MaintenanceCost(Index("created_at"), table);

        Assert.True(random.InsertCostPerTuple > 5 * monotonic.InsertCostPerTuple);
        Assert.True(random.CleanupCostPerDeadTuple > 0);
    }

    [Fact]
    public void Wider_indexes_cost_more_to_maintain()
    {
        TableStatistics table = TestCatalog.OrdersTable();

        IndexMaintenanceCost narrow = _writes.MaintenanceCost(Index("customer_id"), table);
        IndexMaintenanceCost wide = _writes.MaintenanceCost(new IndexCandidate(TestCatalog.Orders, new[] { new IndexKeyColumn("customer_id") }, new[] { "status", "total", "created_at" }), table);

        Assert.True(wide.InsertCostPerTuple > narrow.InsertCostPerTuple);
        Assert.True(wide.CleanupCostPerDeadTuple > narrow.CleanupCostPerDeadTuple);
    }

    [Fact]
    public void Indexing_an_updated_column_breaks_hot_updates_for_every_index()
    {
        var existing = new MaintainedIndex(new IndexMaintenanceCost(1, 0.1), new[] { "id" });
        var onStatus = new MaintainedIndex(new IndexMaintenanceCost(2, 0.2), new[] { "status" });
        var onCustomer = new MaintainedIndex(new IndexMaintenanceCost(2, 0.2), new[] { "customer_id" });
        string[] updated = { "status" };

        double before = _writes.StatementCost(StatementKind.Update, 10, updated, new[] { existing });
        double withHotSafeIndex = _writes.StatementCost(StatementKind.Update, 10, updated, new[] { existing, onCustomer });
        double withHotBreakingIndex = _writes.StatementCost(StatementKind.Update, 10, updated, new[] { existing, onStatus });

        Assert.Equal(10 * 0.1 * 1.1, before, 9);
        Assert.Equal(10 * 0.1 * (1.1 + 2.2), withHotSafeIndex, 9);
        Assert.Equal(10 * 1.0 * (1.1 + 2.2), withHotBreakingIndex, 9);
    }

    [Fact]
    public void Unknown_updated_columns_are_treated_pessimistically()
    {
        var index = new MaintainedIndex(new IndexMaintenanceCost(1, 0.5), new[] { "a" });

        Assert.Equal(3, _writes.StatementCost(StatementKind.Update, 2, null, new[] { index }), 9);
        Assert.Equal(2, _writes.StatementCost(StatementKind.Insert, 2, null, new[] { index }), 9);
        Assert.Equal(1, _writes.StatementCost(StatementKind.Delete, 2, null, new[] { index }), 9);
        Assert.Equal(0, _writes.StatementCost(StatementKind.Select, 2, null, new[] { index }));
        Assert.Equal(0, _writes.StatementCost(StatementKind.Insert, 2, null, Array.Empty<MaintainedIndex>()));
    }

    [Fact]
    public void Rejects_invalid_parameters()
    {
        Assert.Throws<QueryMind.Domain.Common.DomainException>(() => new AnalyticalCostEstimator(new PlannerCostParameters { RandomPageCost = 0 }));
        Assert.Throws<QueryMind.Domain.Common.DomainException>(() => new WritePenaltyModel(PlannerCostParameters.Default, new WriteCostParameters { HotUpdateSuccessRate = 2 }));
    }
}
