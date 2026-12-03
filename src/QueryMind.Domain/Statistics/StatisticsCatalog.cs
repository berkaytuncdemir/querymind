using QueryMind.Domain.Common;

namespace QueryMind.Domain.Statistics;

/// <summary>Statistics for every table of the analysed database.</summary>
public sealed class StatisticsCatalog
{
    private readonly Dictionary<RelationName, TableStatistics> _tables = new();

    public StatisticsCatalog(IEnumerable<TableStatistics> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        foreach (TableStatistics table in tables)
        {
            if (!_tables.TryAdd(table.Relation, table))
            {
                throw new DomainException($"Duplicate statistics for {table.Relation}.");
            }
        }
    }

    public IReadOnlyCollection<TableStatistics> Tables => _tables.Values;

    public TableStatistics? Find(RelationName relation) => _tables.GetValueOrDefault(relation);
}
