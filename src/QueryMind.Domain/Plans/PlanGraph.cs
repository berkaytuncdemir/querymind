using System.Globalization;
using System.Text;

namespace QueryMind.Domain.Plans;

/// <summary>Flattened node of a <see cref="PlanGraph"/>, ready for visualisation.</summary>
public sealed record PlanGraphNode(
    int Id,
    int? ParentId,
    int Depth,
    string NodeType,
    PlanOperatorKind Kind,
    string Label,
    string? Relation,
    string? IndexName,
    double EstimatedTotalCost,
    double EstimatedExclusiveCost,
    double EstimatedRows,
    double? ActualRows,
    double? Loops,
    double? InclusiveTimeMs,
    double? ExclusiveTimeMs,
    double? ExclusiveTimePercent,
    double? RowEstimateError,
    long SharedHitBlocks,
    long SharedReadBlocks,
    bool IsOnCriticalPath);

/// <summary>Directed edge from a parent operator to the child that feeds it rows.</summary>
public sealed record PlanGraphEdge(int SourceId, int TargetId, string? Relationship, double Rows);

/// <summary>Graph projection of a query plan, with the critical (most expensive) path highlighted.</summary>
public sealed class PlanGraph
{
    private PlanGraph(IReadOnlyList<PlanGraphNode> nodes, IReadOnlyList<PlanGraphEdge> edges, IReadOnlyList<int> criticalPath)
    {
        Nodes = nodes;
        Edges = edges;
        CriticalPath = criticalPath;
    }

    public IReadOnlyList<PlanGraphNode> Nodes { get; }

    public IReadOnlyList<PlanGraphEdge> Edges { get; }

    /// <summary>Node ids from the root following, at each level, the child with the highest inclusive cost or time.</summary>
    public IReadOnlyList<int> CriticalPath { get; }

    public static PlanGraph Build(QueryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        IReadOnlyList<int> criticalPath = ComputeCriticalPath(plan);
        var critical = new HashSet<int>(criticalPath);
        double? totalTime = plan.Root.InclusiveTimeMs;

        var nodes = new List<PlanGraphNode>(plan.Nodes.Count);
        var edges = new List<PlanGraphEdge>();
        var depth = new Dictionary<int, int> { [plan.Root.Id] = 0 };
        foreach (PlanNode node in plan.Nodes)
        {
            PlanNode? parent = plan.GetParent(node);
            int nodeDepth = parent is null ? 0 : depth[parent.Id] + 1;
            depth[node.Id] = nodeDepth;
            double? exclusive = node.ExclusiveTimeMs;
            double? percent = exclusive is double e && totalTime is > 0 ? e / totalTime.Value * 100.0 : null;
            nodes.Add(new PlanGraphNode(
                node.Id,
                parent?.Id,
                nodeDepth,
                node.NodeType,
                node.Kind,
                BuildLabel(node),
                node.Relation?.QualifiedName,
                node.IndexName,
                node.Estimate.TotalCost,
                node.ExclusiveEstimatedCost,
                node.Estimate.Rows,
                node.Actual?.Rows,
                node.Actual?.Loops,
                node.InclusiveTimeMs,
                exclusive,
                percent,
                node.RowEstimateError,
                node.Buffers.SharedHit,
                node.Buffers.SharedRead,
                critical.Contains(node.Id)));

            if (parent is not null)
            {
                double rows = node.Actual is { } actual ? actual.TotalRows : node.Estimate.Rows;
                edges.Add(new PlanGraphEdge(parent.Id, node.Id, node.ParentRelationship, rows));
            }
        }

        return new PlanGraph(nodes, edges, criticalPath);
    }

    /// <summary>Human readable operator label in the style of EXPLAIN text output.</summary>
    public static string BuildLabel(PlanNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var label = new StringBuilder();
        if (node.ParallelAware)
        {
            label.Append("Parallel ");
        }

        label.Append(node.NodeType);
        if (node.Kind == PlanOperatorKind.ModifyTable && node.Operation is not null)
        {
            label.Clear().Append(node.Operation);
        }

        if (node.Kind == PlanOperatorKind.Aggregate && node.Strategy is not null and not "Plain")
        {
            label.Clear().Append(node.Strategy switch
            {
                "Hashed" => "HashAggregate",
                "Sorted" => "GroupAggregate",
                "Mixed" => "MixedAggregate",
                _ => node.NodeType,
            });
        }

        if (node.IndexName is not null)
        {
            label.Append(node.Kind == PlanOperatorKind.BitmapIndexScan ? " on " : " using ").Append(node.IndexName);
        }

        if (node.Relation is not null)
        {
            label.Append(" on ").Append(node.Relation.Name);
            if (node.Alias is not null && !string.Equals(node.Alias, node.Relation.Name, StringComparison.Ordinal))
            {
                label.Append(' ').Append(node.Alias);
            }
        }

        if (node.Kind.IsJoin() && node.JoinType is not null and not "Inner")
        {
            label.Append(' ').Append(node.JoinType).Append(" Join");
        }

        if (node.CteName is not null)
        {
            label.Append(CultureInfo.InvariantCulture, $" on {node.CteName}");
        }

        return label.ToString();
    }

    private static List<int> ComputeCriticalPath(QueryPlan plan)
    {
        var path = new List<int>();
        PlanNode? current = plan.Root;
        while (current is not null)
        {
            path.Add(current.Id);
            current = current.Children
                .OrderByDescending(c => c.InclusiveTimeMs ?? c.Estimate.TotalCost)
                .ThenBy(c => c.Id)
                .FirstOrDefault();
        }

        return path;
    }
}
