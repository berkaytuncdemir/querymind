using QueryMind.Domain.Common;

namespace QueryMind.Domain.Plans;

/// <summary>A complete parsed EXPLAIN result for a single statement.</summary>
public sealed class QueryPlan
{
    private readonly List<PlanNode> _nodes;
    private readonly Dictionary<int, PlanNode?> _parents;

    public QueryPlan(
        PlanNode root,
        double? planningTimeMs = null,
        double? executionTimeMs = null,
        BufferUsage? planningBuffers = null,
        IReadOnlyList<TriggerExecution>? triggers = null)
    {
        Root = root ?? throw new ArgumentNullException(nameof(root));
        PlanningTimeMs = planningTimeMs;
        ExecutionTimeMs = executionTimeMs;
        PlanningBuffers = planningBuffers ?? BufferUsage.Empty;
        Triggers = triggers ?? Array.Empty<TriggerExecution>();

        var nodes = new List<PlanNode>();
        var parents = new Dictionary<int, PlanNode?>();
        var stack = new Stack<(PlanNode Node, PlanNode? Parent)>();
        stack.Push((root, null));
        while (stack.Count > 0)
        {
            (PlanNode node, PlanNode? parent) = stack.Pop();
            if (!parents.TryAdd(node.Id, parent))
            {
                throw new DomainException($"Duplicate plan node id {node.Id}.");
            }

            nodes.Add(node);
            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                stack.Push((node.Children[i], node));
            }
        }

        _nodes = nodes;
        _parents = parents;
    }

    public PlanNode Root { get; }

    public double? PlanningTimeMs { get; }

    public double? ExecutionTimeMs { get; }

    public BufferUsage PlanningBuffers { get; }

    public IReadOnlyList<TriggerExecution> Triggers { get; }

    /// <summary>All nodes in pre-order.</summary>
    public IReadOnlyList<PlanNode> Nodes => _nodes;

    /// <summary>True when the plan carries EXPLAIN ANALYZE measurements.</summary>
    public bool IsAnalyzed => Root.Actual is not null;

    /// <summary>Execution time reported by PostgreSQL, or the root node's inclusive time.</summary>
    public double? TotalExecutionTimeMs => ExecutionTimeMs ?? Root.InclusiveTimeMs;

    public PlanNode GetNode(int id)
        => _nodes.FirstOrDefault(n => n.Id == id) ?? throw new DomainException($"Plan node {id} does not exist.");

    public PlanNode? GetParent(PlanNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _parents.TryGetValue(node.Id, out PlanNode? parent)
            ? parent
            : throw new DomainException($"Node {node.Id} does not belong to this plan.");
    }

    /// <summary>Base relations referenced by scans in this plan.</summary>
    public IReadOnlyCollection<RelationName> ReferencedRelations()
        => _nodes.Where(n => n.Relation is not null).Select(n => n.Relation!).Distinct().ToList();
}
