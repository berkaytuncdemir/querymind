namespace QueryMind.Domain.Plans;

/// <summary>Classification of PostgreSQL executor nodes.</summary>
public enum PlanOperatorKind
{
    Other = 0,
    SeqScan,
    IndexScan,
    IndexOnlyScan,
    BitmapHeapScan,
    BitmapIndexScan,
    BitmapAnd,
    BitmapOr,
    TidScan,
    SubqueryScan,
    FunctionScan,
    ValuesScan,
    CteScan,
    WorkTableScan,
    ForeignScan,
    CustomScan,
    SampleScan,
    NestedLoop,
    HashJoin,
    MergeJoin,
    Hash,
    Sort,
    IncrementalSort,
    Aggregate,
    Group,
    WindowAggregate,
    Unique,
    SetOperation,
    Limit,
    LockRows,
    Materialize,
    Memoize,
    Gather,
    GatherMerge,
    Append,
    MergeAppend,
    RecursiveUnion,
    Result,
    ProjectSet,
    ModifyTable,
}

/// <summary>Maps the textual <c>"Node Type"</c> of EXPLAIN JSON to <see cref="PlanOperatorKind"/>.</summary>
public static class PlanOperatorKinds
{
    private static readonly Dictionary<string, PlanOperatorKind> ByNodeType = new(StringComparer.Ordinal)
    {
        ["Seq Scan"] = PlanOperatorKind.SeqScan,
        ["Index Scan"] = PlanOperatorKind.IndexScan,
        ["Index Only Scan"] = PlanOperatorKind.IndexOnlyScan,
        ["Bitmap Heap Scan"] = PlanOperatorKind.BitmapHeapScan,
        ["Bitmap Index Scan"] = PlanOperatorKind.BitmapIndexScan,
        ["BitmapAnd"] = PlanOperatorKind.BitmapAnd,
        ["BitmapOr"] = PlanOperatorKind.BitmapOr,
        ["Tid Scan"] = PlanOperatorKind.TidScan,
        ["Tid Range Scan"] = PlanOperatorKind.TidScan,
        ["Subquery Scan"] = PlanOperatorKind.SubqueryScan,
        ["Function Scan"] = PlanOperatorKind.FunctionScan,
        ["Table Function Scan"] = PlanOperatorKind.FunctionScan,
        ["Values Scan"] = PlanOperatorKind.ValuesScan,
        ["CTE Scan"] = PlanOperatorKind.CteScan,
        ["Named Tuplestore Scan"] = PlanOperatorKind.CteScan,
        ["WorkTable Scan"] = PlanOperatorKind.WorkTableScan,
        ["Foreign Scan"] = PlanOperatorKind.ForeignScan,
        ["Custom Scan"] = PlanOperatorKind.CustomScan,
        ["Sample Scan"] = PlanOperatorKind.SampleScan,
        ["Nested Loop"] = PlanOperatorKind.NestedLoop,
        ["Hash Join"] = PlanOperatorKind.HashJoin,
        ["Merge Join"] = PlanOperatorKind.MergeJoin,
        ["Hash"] = PlanOperatorKind.Hash,
        ["Sort"] = PlanOperatorKind.Sort,
        ["Incremental Sort"] = PlanOperatorKind.IncrementalSort,
        ["Aggregate"] = PlanOperatorKind.Aggregate,
        ["Group"] = PlanOperatorKind.Group,
        ["WindowAgg"] = PlanOperatorKind.WindowAggregate,
        ["Unique"] = PlanOperatorKind.Unique,
        ["SetOp"] = PlanOperatorKind.SetOperation,
        ["Limit"] = PlanOperatorKind.Limit,
        ["LockRows"] = PlanOperatorKind.LockRows,
        ["Materialize"] = PlanOperatorKind.Materialize,
        ["Memoize"] = PlanOperatorKind.Memoize,
        ["Gather"] = PlanOperatorKind.Gather,
        ["Gather Merge"] = PlanOperatorKind.GatherMerge,
        ["Append"] = PlanOperatorKind.Append,
        ["Merge Append"] = PlanOperatorKind.MergeAppend,
        ["Recursive Union"] = PlanOperatorKind.RecursiveUnion,
        ["Result"] = PlanOperatorKind.Result,
        ["ProjectSet"] = PlanOperatorKind.ProjectSet,
        ["ModifyTable"] = PlanOperatorKind.ModifyTable,
    };

    public static PlanOperatorKind FromNodeType(string nodeType)
    {
        ArgumentNullException.ThrowIfNull(nodeType);
        return ByNodeType.TryGetValue(nodeType, out PlanOperatorKind kind) ? kind : PlanOperatorKind.Other;
    }

    /// <summary>Scans that read a base table's heap and are therefore subject to index tuning.</summary>
    public static bool IsRelationScan(this PlanOperatorKind kind)
        => kind is PlanOperatorKind.SeqScan or PlanOperatorKind.IndexScan or PlanOperatorKind.IndexOnlyScan
            or PlanOperatorKind.BitmapHeapScan;

    public static bool IsJoin(this PlanOperatorKind kind)
        => kind is PlanOperatorKind.NestedLoop or PlanOperatorKind.HashJoin or PlanOperatorKind.MergeJoin;

    public static bool IsParallelGather(this PlanOperatorKind kind)
        => kind is PlanOperatorKind.Gather or PlanOperatorKind.GatherMerge;
}
