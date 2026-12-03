using QueryMind.Domain.Common;

namespace QueryMind.Domain.Statistics;

/// <summary>Table level statistics (<c>pg_class</c> + <c>pg_stats</c> + <c>pg_index</c>).</summary>
public sealed class TableStatistics
{
    private readonly Dictionary<string, ColumnStatistics> _columns;

    public TableStatistics(
        RelationName relation,
        double rowCount,
        long pageCount,
        IEnumerable<ColumnStatistics>? columns = null,
        IEnumerable<ExistingIndex>? existingIndexes = null,
        double allVisibleFraction = 0)
    {
        Relation = relation ?? throw new ArgumentNullException(nameof(relation));
        if (rowCount < 0)
        {
            throw new DomainException($"Row count of {relation} must not be negative.");
        }

        if (pageCount < 0)
        {
            throw new DomainException($"Page count of {relation} must not be negative.");
        }

        if (allVisibleFraction is < 0 or > 1)
        {
            throw new DomainException($"All-visible fraction of {relation} must be in [0, 1].");
        }

        RowCount = rowCount;
        PageCount = pageCount;
        AllVisibleFraction = allVisibleFraction;
        _columns = new Dictionary<string, ColumnStatistics>(StringComparer.Ordinal);
        foreach (ColumnStatistics column in columns ?? Enumerable.Empty<ColumnStatistics>())
        {
            if (!_columns.TryAdd(column.Name, column))
            {
                throw new DomainException($"Duplicate statistics for column '{column.Name}' of {relation}.");
            }
        }

        ExistingIndexes = (existingIndexes ?? Enumerable.Empty<ExistingIndex>()).ToList();
    }

    public RelationName Relation { get; }

    /// <summary>Estimated live rows (<c>reltuples</c>).</summary>
    public double RowCount { get; }

    /// <summary>Heap pages (<c>relpages</c>), at least one for cost formulas.</summary>
    public long PageCount { get; }

    /// <summary>Fraction of heap pages marked all-visible (<c>relallvisible / relpages</c>).</summary>
    public double AllVisibleFraction { get; }

    public IReadOnlyCollection<ColumnStatistics> Columns => _columns.Values;

    public IReadOnlyList<ExistingIndex> ExistingIndexes { get; }

    public bool HasColumnCatalog => _columns.Count > 0;

    public ColumnStatistics? FindColumn(string name) => _columns.GetValueOrDefault(name);

    public bool HasColumn(string name) => !HasColumnCatalog || _columns.ContainsKey(name);
}
