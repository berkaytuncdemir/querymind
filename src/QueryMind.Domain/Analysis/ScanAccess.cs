using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;

namespace QueryMind.Domain.Analysis;

/// <summary>A predicate on a column of the scanned relation.</summary>
/// <param name="Column">Column name in the scanned relation.</param>
/// <param name="Kind">Predicate classification.</param>
/// <param name="Operator">Normalised operator with the column on the left.</param>
/// <param name="ListSize">Number of values for IN / = ANY lists, when known.</param>
/// <param name="ComparedTo">Text of the other operand.</param>
/// <param name="IsJoinParameter">True when the other operand is a column of another relation.</param>
public sealed record ColumnPredicate(
    string Column,
    PredicateKind Kind,
    string Operator,
    int? ListSize = null,
    string? ComparedTo = null,
    bool IsJoinParameter = false);

/// <summary>A sort key required directly above the scan.</summary>
public sealed record OrderKey(string Column, SortDirection Direction);

/// <summary>An explicit Sort that an ordered index could make unnecessary.</summary>
/// <param name="Keys">Sort keys, all columns of the scanned relation.</param>
/// <param name="SortCostPerLoop">Exclusive planner cost of the Sort node.</param>
/// <param name="LimitRows">Rows requested by a Limit directly above the Sort, if any.</param>
/// <param name="SortNodeId">Plan node id of the Sort.</param>
public sealed record OrderRequirement(IReadOnlyList<OrderKey> Keys, double SortCostPerLoop, double? LimitRows, int SortNodeId);

/// <summary>An equi-join where an index on <see cref="Column"/> would allow a parameterised nested-loop lookup.</summary>
/// <param name="Column">Join column of the scanned relation.</param>
/// <param name="OtherRelation">Relation on the other side of the join, when it is a base relation.</param>
/// <param name="OuterRows">Rows produced by the other side, i.e. number of index probes.</param>
/// <param name="ReplacedCost">Planner cost of the scan (plus Sort/Materialize) that the lookups would replace.</param>
/// <param name="JoinNodeId">Plan node id of the join.</param>
public sealed record JoinOpportunity(string Column, RelationName? OtherRelation, double OuterRows, double ReplacedCost, int JoinNodeId);

/// <summary>
/// One access to a base relation in one query plan: everything the what-if cost model needs
/// to decide whether a hypothetical index would make it cheaper.
/// </summary>
public sealed class ScanAccess
{
    public ScanAccess(
        string queryId,
        int nodeId,
        RelationName relation,
        string alias,
        PlanOperatorKind scanKind,
        IReadOnlyList<ColumnPredicate> predicates,
        double baselineCostPerLoop,
        double loops,
        double observedRowsPerLoop,
        OrderRequirement? order = null,
        IReadOnlyList<JoinOpportunity>? joins = null,
        IReadOnlySet<string>? requiredColumns = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(queryId);
        ArgumentException.ThrowIfNullOrEmpty(alias);
        if (loops <= 0 || !double.IsFinite(loops))
        {
            throw new DomainException("Scan loops must be a positive finite number.");
        }

        if (baselineCostPerLoop < 0 || observedRowsPerLoop < 0)
        {
            throw new DomainException("Scan cost and rows must not be negative.");
        }

        QueryId = queryId;
        NodeId = nodeId;
        Relation = relation ?? throw new ArgumentNullException(nameof(relation));
        Alias = alias;
        ScanKind = scanKind;
        Predicates = predicates ?? throw new ArgumentNullException(nameof(predicates));
        BaselineCostPerLoop = baselineCostPerLoop;
        Loops = loops;
        ObservedRowsPerLoop = observedRowsPerLoop;
        Order = order;
        Joins = joins ?? Array.Empty<JoinOpportunity>();
        RequiredColumns = requiredColumns;
    }

    public string QueryId { get; }

    public int NodeId { get; }

    public RelationName Relation { get; }

    public string Alias { get; }

    public PlanOperatorKind ScanKind { get; }

    public IReadOnlyList<ColumnPredicate> Predicates { get; }

    public double BaselineCostPerLoop { get; }

    public double Loops { get; }

    /// <summary>Rows returned per loop after all filters (actual when analysed, else estimated).</summary>
    public double ObservedRowsPerLoop { get; }

    public OrderRequirement? Order { get; }

    public IReadOnlyList<JoinOpportunity> Joins { get; }

    /// <summary>Columns the plan reads from this relation (needs EXPLAIN VERBOSE); null when unknown.</summary>
    public IReadOnlySet<string>? RequiredColumns { get; }

    public double BaselineCost => BaselineCostPerLoop * Loops;

    public IEnumerable<ColumnPredicate> SargablePredicates => Predicates.Where(p => p.Kind.IsIndexSargable());
}
