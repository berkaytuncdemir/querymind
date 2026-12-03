using QueryMind.Domain.Common;

namespace QueryMind.Domain.Statistics;

/// <summary>
/// Column statistics with <c>pg_stats</c> semantics.
/// <see cref="DistinctValues"/> follows <c>n_distinct</c>: a positive value is an absolute count,
/// a negative value is the negated fraction of rows that are distinct (-1 = unique).
/// </summary>
public sealed record ColumnStatistics
{
    /// <summary>PostgreSQL's DEFAULT_NUM_DISTINCT, used when nothing is known.</summary>
    public const double DefaultDistinctValues = 200;

    public ColumnStatistics(string name, int averageWidthBytes, double distinctValues, double nullFraction = 0, double correlation = 0)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("Column name must not be empty.");
        }

        if (averageWidthBytes <= 0)
        {
            throw new DomainException($"Average width of column '{name}' must be positive.");
        }

        if (distinctValues == 0 || distinctValues < -1)
        {
            throw new DomainException($"n_distinct of column '{name}' must be > 0 or in [-1, 0).");
        }

        if (nullFraction is < 0 or > 1)
        {
            throw new DomainException($"Null fraction of column '{name}' must be in [0, 1].");
        }

        if (correlation is < -1 or > 1)
        {
            throw new DomainException($"Correlation of column '{name}' must be in [-1, 1].");
        }

        Name = name;
        AverageWidthBytes = averageWidthBytes;
        DistinctValues = distinctValues;
        NullFraction = nullFraction;
        Correlation = correlation;
    }

    public string Name { get; }

    public int AverageWidthBytes { get; }

    public double DistinctValues { get; }

    public double NullFraction { get; }

    /// <summary>Statistical correlation between physical row order and logical column order.</summary>
    public double Correlation { get; }

    /// <summary>Absolute number of distinct values for a table of <paramref name="rowCount"/> rows (at least 1).</summary>
    public double ResolveDistinctValues(double rowCount)
    {
        double distinct = DistinctValues > 0 ? DistinctValues : -DistinctValues * rowCount;
        return Math.Max(1, Math.Min(distinct, Math.Max(1, rowCount)));
    }
}
