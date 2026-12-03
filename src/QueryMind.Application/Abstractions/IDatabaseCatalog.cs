using QueryMind.Domain.Common;
using QueryMind.Domain.Statistics;

namespace QueryMind.Application.Abstractions;

/// <summary>Captures execution plans from the target database.</summary>
public interface IPlanSource
{
    /// <summary>
    /// Returns <c>EXPLAIN (FORMAT JSON)</c> output for <paramref name="sql"/>. Parameterised statements
    /// (<c>$1</c>, <c>$2</c>, …) are planned as generic plans. When <paramref name="analyze"/> is true the
    /// statement is executed inside a transaction that is always rolled back.
    /// </summary>
    Task<string> ExplainAsync(string sql, bool analyze, CancellationToken cancellationToken);
}

/// <summary>Reads planner statistics (<c>pg_class</c>, <c>pg_stats</c>, <c>pg_index</c>) from the target database.</summary>
public interface IStatisticsSource
{
    Task<StatisticsCatalog> CollectAsync(IEnumerable<RelationName> relations, CancellationToken cancellationToken);
}

/// <summary>Connectivity and capability report of one configured database.</summary>
public sealed record DatabaseStatus(
    string Role,
    bool Configured,
    bool Reachable,
    string? Database,
    string? ServerVersion,
    string? HypoPgVersion,
    string? Error);

public interface IDatabaseStatusProbe
{
    Task<IReadOnlyList<DatabaseStatus>> ProbeAsync(CancellationToken cancellationToken);
}
