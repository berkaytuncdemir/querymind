using QueryMind.Application.Plans;
using QueryMind.Application.Tests.Support;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Tests;

public sealed class ExplainJsonParserTests
{
    private readonly ExplainJsonParser _parser = new();

    [Fact]
    public void Parses_analyze_buffers_verbose_sequential_scan()
    {
        QueryPlan plan = _parser.Parse(Fixture.Load("seq_scan_filter.json"));

        PlanNode root = plan.Root;
        Assert.Equal(PlanOperatorKind.SeqScan, root.Kind);
        Assert.Equal("public.orders", root.Relation!.QualifiedName);
        Assert.Equal("orders", root.Alias);
        Assert.Equal(23334.00, root.Estimate.TotalCost);
        Assert.Equal(9, root.Estimate.Rows);
        Assert.Equal(14, root.Estimate.Width);
        Assert.NotNull(root.Actual);
        Assert.Equal(61.380, root.Actual!.TotalTimeMs);
        Assert.Equal(11, root.Actual.Rows);
        Assert.Equal(999989, root.RowsRemovedByFilter);
        Assert.Equal(new[] { "orders.id", "orders.total" }, root.Output);
        Assert.Equal(2112, root.Buffers.SharedHit);
        Assert.Equal(6222, root.Buffers.SharedRead);
        Assert.Equal(0.152, plan.PlanningTimeMs);
        Assert.Equal(61.412, plan.ExecutionTimeMs);
        Assert.Equal(12, plan.PlanningBuffers.SharedHit);
        Assert.True(plan.IsAnalyzed);
        Assert.Empty(root.AdditionalProperties);
    }

    [Fact]
    public void Assigns_preorder_ids_and_parent_links()
    {
        QueryPlan plan = _parser.Parse(Fixture.Load("hash_join.json"));

        Assert.Equal(new[] { 0, 1, 2, 3 }, plan.Nodes.Select(n => n.Id));
        Assert.Equal(
            new[] { PlanOperatorKind.HashJoin, PlanOperatorKind.SeqScan, PlanOperatorKind.Hash, PlanOperatorKind.SeqScan },
            plan.Nodes.Select(n => n.Kind));
        Assert.Equal("(o.customer_id = c.id)", plan.Root.HashCondition);
        Assert.Same(plan.GetNode(2), plan.GetParent(plan.GetNode(3)));
        Assert.Null(plan.GetParent(plan.Root));
        Assert.Equal("Inner", plan.GetNode(2).ParentRelationship);
        Assert.Equal(1024, plan.GetNode(2).Hash!.Buckets);
        Assert.False(plan.GetNode(2).Hash!.SpilledToDisk);
        Assert.Equal(2, plan.ReferencedRelations().Count);
    }

    [Fact]
    public void Marks_nodes_below_gather_as_parallel_workers()
    {
        QueryPlan plan = _parser.Parse(Fixture.Load("nested_loop_parallel.json"));

        Assert.False(plan.Root.ExecutesInParallelWorker);
        Assert.All(plan.Nodes.Skip(1), n => Assert.True(n.ExecutesInParallelWorker));
        Assert.True(plan.GetNode(2).ParallelAware);
        Assert.Equal(2, plan.Root.WorkersLaunched);
    }

    [Fact]
    public void Parses_bitmap_sort_spill_and_lossy_blocks()
    {
        QueryPlan plan = _parser.Parse(Fixture.Load("bitmap_sort_spill.json"));

        PlanNode sort = plan.Root;
        Assert.True(sort.Sort!.SpilledToDisk);
        Assert.Equal("external merge", sort.Sort.Method);
        Assert.Equal(25480, sort.Sort.SpaceUsedKb);
        Assert.Equal(new[] { "events.user_id", "events.created_at" }, sort.SortKeys);
        Assert.Equal(3190, sort.Buffers.TempWritten);

        PlanNode heap = plan.GetNode(1);
        Assert.Equal(19500, heap.LossyHeapBlocks);
        Assert.Equal(20000, heap.ExactHeapBlocks);
        PlanNode bitmapIndex = plan.GetNode(2);
        Assert.Equal(PlanOperatorKind.BitmapIndexScan, bitmapIndex.Kind);
        Assert.Equal("events_kind_idx", bitmapIndex.IndexName);
        Assert.Null(bitmapIndex.Relation);
    }

    [Fact]
    public void Parses_modify_table_and_triggers()
    {
        QueryPlan plan = _parser.Parse(Fixture.Load("update_by_pk.json"));

        Assert.Equal(PlanOperatorKind.ModifyTable, plan.Root.Kind);
        Assert.Equal("Update", plan.Root.Operation);
        Assert.Equal("orders_pkey", plan.GetNode(1).IndexName);
        Assert.Equal("Forward", plan.GetNode(1).ScanDirection);
        TriggerExecution trigger = Assert.Single(plan.Triggers);
        Assert.Equal("orders_audit", trigger.Name);
        Assert.Equal(1, trigger.Calls);
    }

    [Fact]
    public void Accepts_plain_explain_without_analyze()
    {
        const string json = """
            [{"Plan": {"Node Type": "Index Scan", "Index Name": "orders_pkey", "Relation Name": "orders", "Alias": "orders",
              "Startup Cost": 0.42, "Total Cost": 8.44, "Plan Rows": 1, "Plan Width": 40, "Index Cond": "(id = 1)"}}]
            """;

        QueryPlan plan = _parser.Parse(json);

        Assert.False(plan.IsAnalyzed);
        Assert.Null(plan.Root.Actual);
        Assert.Null(plan.Root.InclusiveTimeMs);
        Assert.Null(plan.Root.RowEstimateError);
        Assert.Equal(1, plan.Root.EffectiveLoops);
        Assert.Null(plan.TotalExecutionTimeMs);
    }

    [Fact]
    public void Accepts_single_object_and_fractional_actual_rows()
    {
        const string json = """
            {"Plan": {"Node Type": "Seq Scan", "Relation Name": "t", "Startup Cost": 0, "Total Cost": 10,
              "Plan Rows": 3, "Plan Width": 4, "Actual Startup Time": 0, "Actual Total Time": 0.5,
              "Actual Rows": 2.50, "Actual Loops": 4}}
            """;

        QueryPlan plan = _parser.Parse(json);

        Assert.Equal(2.5, plan.Root.Actual!.Rows);
        Assert.Equal(10, plan.Root.Actual.TotalRows);
        Assert.Equal("public.t", plan.Root.Relation!.QualifiedName);
    }

    [Fact]
    public void Accepts_text_copied_from_psql()
    {
        string json = Fixture.Load("insert_values.json");
        string psql = "                QUERY PLAN\n-------------------------------------\n"
            + string.Join("\n", json.Split('\n').Select(line => " " + line.TrimEnd('\r') + "+"))
            + "\n(1 row)\n";

        QueryPlan plan = _parser.Parse(psql);

        Assert.Equal("Insert", plan.Root.Operation);
        Assert.Equal(PlanOperatorKind.Result, plan.Root.Children[0].Kind);
    }

    [Fact]
    public void Parses_multiple_statements()
    {
        string first = Fixture.Load("insert_values.json").Trim()[1..^1];
        string second = Fixture.Load("update_by_pk.json").Trim()[1..^1];

        IReadOnlyList<QueryPlan> plans = _parser.ParseAll("[" + first + "," + second + "]");

        Assert.Equal(2, plans.Count);
        Assert.Throws<ExplainParseException>(() => _parser.Parse("[" + first + "," + second + "]"));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("[1]")]
    [InlineData("\"text\"")]
    [InlineData("[{\"Plan\": {\"Total Cost\": 1}}]")]
    [InlineData("[{\"Planning Time\": 1}]")]
    [InlineData("[{\"Plan\": {\"Node Type\": \"Seq Scan\", \"Startup Cost\": 0, \"Total Cost\": \"abc\", \"Plan Rows\": 1}}]")]
    [InlineData("[{\"Plan\": {\"Node Type\": \"Seq Scan\", \"Startup Cost\": 0, \"Total Cost\": 1, \"Plan Rows\": 1, \"Plans\": {}}}]")]
    public void Rejects_malformed_input(string input)
    {
        Assert.Throws<ExplainParseException>(() => _parser.Parse(input));
    }

    [Fact]
    public void Error_reports_json_path_of_offending_node()
    {
        const string json = """
            [{"Plan": {"Node Type": "Hash Join", "Startup Cost": 0, "Total Cost": 1, "Plan Rows": 1,
              "Plans": [{"Node Type": "Seq Scan", "Startup Cost": 0, "Total Cost": 1, "Plan Rows": 1},
                        {"Startup Cost": 0, "Total Cost": 1, "Plan Rows": 1}]}}]
            """;

        ExplainParseException error = Assert.Throws<ExplainParseException>(() => _parser.Parse(json));

        Assert.Equal("$[0].Plan.Plans[1]", error.JsonPath);
    }

    [Fact]
    public void Unknown_node_types_are_preserved_as_other()
    {
        const string json = """
            [{"Plan": {"Node Type": "Some Future Node", "Startup Cost": 0, "Total Cost": 1, "Plan Rows": 1,
              "Future Counter": 7, "Future Label": "x"}}]
            """;

        QueryPlan plan = _parser.Parse(json);

        Assert.Equal(PlanOperatorKind.Other, plan.Root.Kind);
        Assert.Equal("Some Future Node", plan.Root.NodeType);
        Assert.Equal("7", plan.Root.AdditionalProperties["Future Counter"]);
        Assert.Equal("x", plan.Root.AdditionalProperties["Future Label"]);
    }
}
