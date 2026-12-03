using QueryMind.Domain.Common;

namespace QueryMind.Domain.Plans;

/// <summary>An immutable node of a PostgreSQL execution plan tree.</summary>
public sealed class PlanNode
{
    private readonly IReadOnlyList<PlanNode> _children = Array.Empty<PlanNode>();

    /// <summary>Pre-order position inside the plan, starting at 0 for the root.</summary>
    public required int Id { get; init; }

    public required string NodeType { get; init; }

    public PlanOperatorKind Kind => PlanOperatorKinds.FromNodeType(NodeType);

    public string? ParentRelationship { get; init; }

    public string? SubplanName { get; init; }

    public RelationName? Relation { get; init; }

    public string? Alias { get; init; }

    public string? IndexName { get; init; }

    public string? ScanDirection { get; init; }

    public string? JoinType { get; init; }

    public bool? InnerUnique { get; init; }

    public string? Strategy { get; init; }

    /// <summary>ModifyTable operation: Insert, Update, Delete or Merge.</summary>
    public string? Operation { get; init; }

    public string? CteName { get; init; }

    public bool ParallelAware { get; init; }

    /// <summary>True when the node runs inside parallel workers (below Gather / Gather Merge).</summary>
    public bool ExecutesInParallelWorker { get; init; }

    public required PlanEstimate Estimate { get; init; }

    public ActualExecution? Actual { get; init; }

    public BufferUsage Buffers { get; init; } = BufferUsage.Empty;

    public string? Filter { get; init; }

    public string? IndexCondition { get; init; }

    public string? RecheckCondition { get; init; }

    public string? HashCondition { get; init; }

    public string? MergeCondition { get; init; }

    public string? JoinFilter { get; init; }

    public double RowsRemovedByFilter { get; init; }

    public double RowsRemovedByJoinFilter { get; init; }

    public double RowsRemovedByIndexRecheck { get; init; }

    public double? HeapFetches { get; init; }

    public long? ExactHeapBlocks { get; init; }

    public long? LossyHeapBlocks { get; init; }

    public IReadOnlyList<string> SortKeys { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> GroupKeys { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Output { get; init; } = Array.Empty<string>();

    public SortDetails? Sort { get; init; }

    public HashDetails? Hash { get; init; }

    public int? WorkersPlanned { get; init; }

    public int? WorkersLaunched { get; init; }

    /// <summary>EXPLAIN properties that QueryMind does not model explicitly, kept as raw text.</summary>
    public IReadOnlyDictionary<string, string> AdditionalProperties { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public IReadOnlyList<PlanNode> Children
    {
        get => _children;
        init => _children = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Loops the node really executed (1 for plain EXPLAIN).</summary>
    public double EffectiveLoops => Actual is { WasExecuted: true } actual ? actual.Loops : 1;

    /// <summary>Wall-clock time spent in this node and its subtree, in ms.</summary>
    public double? InclusiveTimeMs
    {
        get
        {
            if (Actual is null)
            {
                return null;
            }

            // Parallel workers report averages per process; the processes run concurrently.
            return ExecutesInParallelWorker ? Actual.TotalTimeMs : Actual.TotalTimeMs * Actual.Loops;
        }
    }

    /// <summary>Time spent in this node alone (inclusive minus children), in ms.</summary>
    public double? ExclusiveTimeMs
    {
        get
        {
            if (InclusiveTimeMs is not double inclusive)
            {
                return null;
            }

            double children = 0;
            foreach (PlanNode child in _children)
            {
                children += child.InclusiveTimeMs ?? 0;
            }

            return Math.Max(0, inclusive - children);
        }
    }

    /// <summary>Planner cost attributable to this node alone.</summary>
    public double ExclusiveEstimatedCost
    {
        get
        {
            double children = 0;
            foreach (PlanNode child in _children)
            {
                children += child.Estimate.TotalCost;
            }

            return Math.Max(0, Estimate.TotalCost - children);
        }
    }

    /// <summary>Buffers touched by this node alone.</summary>
    public BufferUsage ExclusiveBuffers
    {
        get
        {
            BufferUsage children = BufferUsage.Empty;
            foreach (PlanNode child in _children)
            {
                children = children.Add(child.Buffers);
            }

            return Buffers.SubtractClamped(children);
        }
    }

    /// <summary>
    /// Cardinality misestimate as a q-error: max(estimated/actual, actual/estimated), both clamped to 1 row.
    /// Null when the node was not analysed or never executed.
    /// </summary>
    public double? RowEstimateError
    {
        get
        {
            if (Actual is not { WasExecuted: true } actual)
            {
                return null;
            }

            double estimated = Math.Max(1, Estimate.Rows);
            double measured = Math.Max(1, actual.Rows);
            return Math.Max(estimated / measured, measured / estimated);
        }
    }

    /// <summary>Alias used to qualify columns of this node's relation in plan expressions.</summary>
    public string? EffectiveAlias => Alias ?? Relation?.Name;

    /// <summary>Pre-order traversal of this node and all descendants.</summary>
    public IEnumerable<PlanNode> DescendantsAndSelf()
    {
        var stack = new Stack<PlanNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            PlanNode node = stack.Pop();
            yield return node;
            for (int i = node._children.Count - 1; i >= 0; i--)
            {
                stack.Push(node._children[i]);
            }
        }
    }

    public override string ToString() => $"#{Id} {NodeType}";
}
