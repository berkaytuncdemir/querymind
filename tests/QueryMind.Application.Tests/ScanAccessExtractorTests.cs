using QueryMind.Application.Analysis;
using QueryMind.Application.Plans;
using QueryMind.Application.Tests.Support;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Tests;

public sealed class ScanAccessExtractorTests
{
    private readonly ExplainJsonParser _parser = new();
    private readonly ScanAccessExtractor _extractor = new();

    private IReadOnlyList<ScanAccess> Extract(string fixture) => _extractor.Extract("q1", _parser.Parse(Fixture.Load(fixture)));

    [Fact]
    public void Sequential_scan_yields_predicates_and_required_columns()
    {
        ScanAccess access = Assert.Single(Extract("seq_scan_filter.json"));

        Assert.Equal(TestCatalog.Orders, access.Relation);
        Assert.Equal(PlanOperatorKind.SeqScan, access.ScanKind);
        Assert.Equal(23334, access.BaselineCost);
        Assert.Equal(1, access.Loops);
        Assert.Equal(11, access.ObservedRowsPerLoop);
        Assert.Equal(new[] { "customer_id", "status" }, access.Predicates.Select(p => p.Column));
        Assert.All(access.Predicates, p => Assert.Equal(PredicateKind.Equality, p.Kind));
        Assert.Equal(new[] { "customer_id", "id", "status", "total" }, access.RequiredColumns!.OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact]
    public void Sort_with_limit_becomes_order_requirement()
    {
        ScanAccess access = Assert.Single(Extract("order_limit.json"));

        OrderRequirement order = access.Order!;
        Assert.Equal(new[] { new OrderKey("created_at", SortDirection.Descending) }, order.Keys);
        Assert.Equal(20, order.LimitRows);
        Assert.Equal(21359.50 - 20834.00, order.SortCostPerLoop, 6);
        Assert.Equal(1, order.SortNodeId);
    }

    [Fact]
    public void Hash_join_creates_lookup_opportunities_for_both_sides()
    {
        IReadOnlyList<ScanAccess> accesses = Extract("hash_join.json");

        ScanAccess orders = accesses.Single(a => a.Alias == "o");
        ScanAccess customers = accesses.Single(a => a.Alias == "c");
        JoinOpportunity ordersJoin = Assert.Single(orders.Joins);
        Assert.Equal("customer_id", ordersJoin.Column);
        Assert.Equal(TestCatalog.Customers, ordersJoin.OtherRelation);
        Assert.Equal(51, ordersJoin.OuterRows);
        Assert.Equal(18334, ordersJoin.ReplacedCost);

        JoinOpportunity customersJoin = Assert.Single(customers.Joins);
        Assert.Equal("id", customersJoin.Column);
        Assert.Equal(1_000_000, customersJoin.OuterRows);
        Assert.Equal("country", Assert.Single(customers.Predicates).Column);
        Assert.Null(customers.RequiredColumns);
    }

    [Fact]
    public void Nested_loop_only_parameterises_inner_side_and_collapses_parallel_workers()
    {
        IReadOnlyList<ScanAccess> accesses = Extract("nested_loop_parallel.json");

        ScanAccess orders = accesses.Single(a => a.Alias == "o");
        ScanAccess lineItems = accesses.Single(a => a.Alias == "li");
        Assert.Empty(orders.Joins);
        Assert.Equal(1, orders.Loops);
        Assert.Equal(167 * 3, orders.ObservedRowsPerLoop);
        Assert.Equal(PredicateKind.Range, Assert.Single(orders.Predicates).Kind);

        JoinOpportunity join = Assert.Single(lineItems.Joins);
        Assert.Equal("order_id", join.Column);
        Assert.Equal(167 * 3, join.OuterRows);
    }

    [Fact]
    public void Bitmap_heap_scan_uses_recheck_condition_and_flags_function_predicates()
    {
        ScanAccess access = Assert.Single(Extract("bitmap_sort_spill.json"));

        Assert.Equal(PlanOperatorKind.BitmapHeapScan, access.ScanKind);
        ColumnPredicate inList = access.Predicates.Single(p => p.Column == "kind");
        Assert.Equal(PredicateKind.InList, inList.Kind);
        Assert.Equal(3, inList.ListSize);
        Assert.Equal(PredicateKind.FunctionOnColumn, access.Predicates.Single(p => p.Column == "country").Kind);
        Assert.Equal(new[] { "user_id", "created_at" }, access.Order!.Keys.Select(k => k.Column));
        Assert.Equal(99500 - 61000, access.Order.SortCostPerLoop);
        Assert.Null(access.Order.LimitRows);
    }

    [Fact]
    public void Write_plan_exposes_scan_of_modified_table()
    {
        ScanAccess access = Assert.Single(Extract("update_by_pk.json"));

        Assert.Equal(PlanOperatorKind.IndexScan, access.ScanKind);
        Assert.Equal("id", Assert.Single(access.Predicates).Column);
    }

    [Fact]
    public void Plans_without_relations_produce_no_accesses()
    {
        Assert.Empty(Extract("insert_values.json"));
    }
}
