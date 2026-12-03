using QueryMind.Domain.Common;
using QueryMind.Domain.Plans;

namespace QueryMind.Domain.Tests;

public sealed class PlanTests
{
    private static int _nextId;

    private static PlanNode Node(
        string type,
        double totalCost,
        double? timeMs = null,
        double loops = 1,
        double rows = 10,
        double estimatedRows = 10,
        bool parallel = false,
        BufferUsage? buffers = null,
        params PlanNode[] children)
        => new()
        {
            Id = _nextId++,
            NodeType = type,
            Estimate = new PlanEstimate(0, totalCost, estimatedRows, 8),
            Actual = timeMs is double t ? new ActualExecution(0, t, rows, loops) : null,
            ExecutesInParallelWorker = parallel,
            Buffers = buffers ?? BufferUsage.Empty,
            Children = children,
        };

    [Fact]
    public void Exclusive_time_subtracts_children_and_multiplies_loops()
    {
        PlanNode inner = Node("Index Scan", 8, timeMs: 0.01, loops: 1000);
        PlanNode outer = Node("Seq Scan", 100, timeMs: 5);
        PlanNode join = Node("Nested Loop", 200, timeMs: 20, buffers: null, children: new[] { outer, inner });

        Assert.Equal(10, inner.InclusiveTimeMs!.Value, 9);
        Assert.Equal(5, join.ExclusiveTimeMs!.Value, 9);
        Assert.Equal(92, join.ExclusiveEstimatedCost);
    }

    [Fact]
    public void Parallel_worker_time_is_not_multiplied_by_loops()
    {
        PlanNode worker = Node("Seq Scan", 100, timeMs: 30, loops: 3, parallel: true);
        PlanNode gather = Node("Gather", 120, timeMs: 32, children: new[] { worker });

        Assert.Equal(30, worker.InclusiveTimeMs);
        Assert.Equal(2, gather.ExclusiveTimeMs!.Value, 9);
    }

    [Fact]
    public void Exclusive_values_are_clamped_at_zero()
    {
        PlanNode child = Node("Seq Scan", 100, timeMs: 50, buffers: new BufferUsage { SharedHit = 10 });
        PlanNode parent = Node("Limit", 10, timeMs: 1, buffers: new BufferUsage { SharedHit = 5 }, children: new[] { child });

        Assert.Equal(0, parent.ExclusiveTimeMs);
        Assert.Equal(0, parent.ExclusiveEstimatedCost);
        Assert.Equal(0, parent.ExclusiveBuffers.SharedHit);
    }

    [Theory]
    [InlineData(100, 10, 10)]
    [InlineData(10, 100, 10)]
    [InlineData(0, 0, 1)]
    [InlineData(1, 0.5, 1)]
    public void Row_estimate_error_is_symmetric_q_error(double estimated, double actual, double expected)
    {
        PlanNode node = Node("Seq Scan", 1, timeMs: 1, rows: actual, estimatedRows: estimated);

        Assert.Equal(expected, node.RowEstimateError!.Value, 9);
    }

    [Fact]
    public void Never_executed_nodes_have_no_q_error()
    {
        PlanNode node = Node("Seq Scan", 1, timeMs: 0, loops: 0);

        Assert.Null(node.RowEstimateError);
        Assert.Equal(1, node.EffectiveLoops);
        Assert.False(node.Actual!.WasExecuted);
    }

    [Fact]
    public void Buffer_arithmetic_and_hit_ratio()
    {
        var a = new BufferUsage { SharedHit = 90, SharedRead = 10, TempWritten = 3, IoReadTimeMs = 1.5 };
        var b = new BufferUsage { SharedHit = 10, SharedRead = 10, TempWritten = 5 };

        BufferUsage sum = a.Add(b);
        BufferUsage diff = a.SubtractClamped(b);

        Assert.Equal(100, sum.SharedHit);
        Assert.Equal(8, sum.TempWritten);
        Assert.Equal(80, diff.SharedHit);
        Assert.Equal(0, diff.SharedRead);
        Assert.Equal(0, diff.TempWritten);
        Assert.Equal(0.9, a.SharedHitRatio);
        Assert.Null(BufferUsage.Empty.SharedHitRatio);
    }

    [Fact]
    public void Query_plan_indexes_nodes_and_rejects_duplicate_ids()
    {
        PlanNode leaf = new() { Id = 1, NodeType = "Seq Scan", Estimate = new PlanEstimate(0, 1, 1, 1), Relation = new RelationName("public", "t") };
        PlanNode root = new() { Id = 0, NodeType = "Limit", Estimate = new PlanEstimate(0, 1, 1, 1), Children = new[] { leaf } };
        var plan = new QueryPlan(root, executionTimeMs: 3);

        Assert.Same(leaf, plan.GetNode(1));
        Assert.Same(root, plan.GetParent(leaf));
        Assert.Equal(3, plan.TotalExecutionTimeMs);
        Assert.False(plan.IsAnalyzed);
        Assert.Throws<DomainException>(() => plan.GetNode(9));
        Assert.Equal(new[] { 0, 1 }, root.DescendantsAndSelf().Select(n => n.Id));

        PlanNode duplicate = new() { Id = 0, NodeType = "Seq Scan", Estimate = new PlanEstimate(0, 1, 1, 1) };
        Assert.Throws<DomainException>(() => new QueryPlan(new PlanNode { Id = 0, NodeType = "Limit", Estimate = new PlanEstimate(0, 1, 1, 1), Children = new[] { duplicate } }));
    }

    [Theory]
    [InlineData("Seq Scan", PlanOperatorKind.SeqScan)]
    [InlineData("Gather Merge", PlanOperatorKind.GatherMerge)]
    [InlineData("Tid Range Scan", PlanOperatorKind.TidScan)]
    [InlineData("WindowAgg", PlanOperatorKind.WindowAggregate)]
    [InlineData("Unknown Thing", PlanOperatorKind.Other)]
    public void Maps_node_types(string nodeType, PlanOperatorKind kind)
    {
        Assert.Equal(kind, PlanOperatorKinds.FromNodeType(nodeType));
    }

    [Fact]
    public void Labels_follow_explain_text_conventions()
    {
        PlanNode indexScan = new()
        {
            Id = 0,
            NodeType = "Index Scan",
            Estimate = new PlanEstimate(0, 1, 1, 1),
            IndexName = "orders_pkey",
            Relation = new RelationName("public", "orders"),
            Alias = "o",
        };
        PlanNode aggregate = new() { Id = 1, NodeType = "Aggregate", Strategy = "Hashed", Estimate = new PlanEstimate(0, 1, 1, 1) };
        PlanNode join = new() { Id = 2, NodeType = "Hash Join", JoinType = "Left", Estimate = new PlanEstimate(0, 1, 1, 1) };
        PlanNode parallel = new() { Id = 3, NodeType = "Seq Scan", ParallelAware = true, Relation = new RelationName("public", "t"), Estimate = new PlanEstimate(0, 1, 1, 1) };
        PlanNode insert = new() { Id = 4, NodeType = "ModifyTable", Operation = "Insert", Relation = new RelationName("public", "t"), Estimate = new PlanEstimate(0, 1, 1, 1) };

        Assert.Equal("Index Scan using orders_pkey on orders o", PlanGraph.BuildLabel(indexScan));
        Assert.Equal("HashAggregate", PlanGraph.BuildLabel(aggregate));
        Assert.Equal("Hash Join Left Join", PlanGraph.BuildLabel(join));
        Assert.Equal("Parallel Seq Scan on t", PlanGraph.BuildLabel(parallel));
        Assert.Equal("Insert on t", PlanGraph.BuildLabel(insert));
    }

    [Fact]
    public void Graph_uses_estimated_cost_for_critical_path_without_analyze()
    {
        PlanNode cheap = new() { Id = 1, NodeType = "Seq Scan", Estimate = new PlanEstimate(0, 10, 1, 1) };
        PlanNode expensive = new() { Id = 2, NodeType = "Seq Scan", Estimate = new PlanEstimate(0, 500, 1, 1) };
        PlanNode root = new() { Id = 0, NodeType = "Hash Join", Estimate = new PlanEstimate(0, 600, 1, 1), Children = new[] { cheap, expensive } };

        PlanGraph graph = PlanGraph.Build(new QueryPlan(root));

        Assert.Equal(new[] { 0, 2 }, graph.CriticalPath);
        Assert.All(graph.Nodes, n => Assert.Null(n.ExclusiveTimePercent));
        Assert.Equal(new[] { 1.0, 1.0 }, graph.Edges.Select(e => e.Rows));
    }
}
