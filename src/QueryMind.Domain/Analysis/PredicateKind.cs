namespace QueryMind.Domain.Analysis;

/// <summary>How a column is constrained by a predicate, from the point of view of a B-tree.</summary>
public enum PredicateKind
{
    /// <summary><c>col = const</c>, <c>col = $1</c> or <c>col = other.col</c>.</summary>
    Equality,

    /// <summary><c>col = ANY ('{...}')</c> / <c>col IN (...)</c>.</summary>
    InList,

    /// <summary><c>col &lt; / &lt;= / &gt; / &gt;= const</c>.</summary>
    Range,

    IsNull,

    IsNotNull,

    NotEqual,

    /// <summary>LIKE / ILIKE / regex; not usable by a default-opclass B-tree.</summary>
    PatternMatch,

    /// <summary>Column wrapped in a function, e.g. <c>lower(email) = 'x'</c> (needs an expression index).</summary>
    FunctionOnColumn,

    /// <summary>Column referenced inside an OR.</summary>
    Disjunction,

    Other,
}

public static class PredicateKinds
{
    /// <summary>True when a B-tree key on the column can bound the scan.</summary>
    public static bool IsIndexSargable(this PredicateKind kind)
        => kind is PredicateKind.Equality or PredicateKind.InList or PredicateKind.Range or PredicateKind.IsNull;

    /// <summary>True for predicates that let the next B-tree key column still be used.</summary>
    public static bool IsEqualityLike(this PredicateKind kind)
        => kind is PredicateKind.Equality or PredicateKind.InList or PredicateKind.IsNull;
}
