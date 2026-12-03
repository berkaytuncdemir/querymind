using QueryMind.Application.Live;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Statistics;

namespace QueryMind.Api.Contracts;

public sealed record AnalyzePlanRequest(string ExplainJson);

/// <summary>Captures a plan of <see cref="Sql"/> from the target database. ANALYZE is only allowed for SELECT statements.</summary>
public sealed record CapturePlanRequest(string Sql, bool Analyze = false);

/// <summary>Explains a plan given as EXPLAIN JSON, or captured from the target when only SQL is given.</summary>
public sealed record ExplainPlanRequest(string? Sql = null, string? ExplainJson = null, bool Analyze = false);

public sealed record WorkloadQueryDto(string Id, string Sql, double Frequency, string? ExplainJson = null, double? RowsAffectedPerExecution = null);

public sealed record ColumnStatisticsDto(string Name, int AverageWidthBytes, double DistinctValues, double NullFraction = 0, double Correlation = 0);

public sealed record ExistingIndexDto(string Name, IReadOnlyList<string> KeyColumns, IReadOnlyList<string>? IncludeColumns = null, bool IsUnique = false);

public sealed record TableStatisticsDto(
    string Table,
    double RowCount,
    long PageCount,
    IReadOnlyList<ColumnStatisticsDto>? Columns = null,
    IReadOnlyList<ExistingIndexDto>? ExistingIndexes = null,
    double AllVisibleFraction = 0)
{
    public TableStatistics ToDomain() => new(
        RelationName.Parse(Table),
        RowCount,
        PageCount,
        Columns?.Select(c => new ColumnStatistics(c.Name, c.AverageWidthBytes, c.DistinctValues, c.NullFraction, c.Correlation)),
        ExistingIndexes?.Select(i => new ExistingIndex(i.Name, i.KeyColumns, i.IncludeColumns, i.IsUnique)),
        AllVisibleFraction);
}

/// <summary>Offline recommendation: plans and statistics are supplied by the caller.</summary>
public sealed record RecommendRequest(
    IReadOnlyList<WorkloadQueryDto> Queries,
    IReadOnlyList<TableStatisticsDto> Tables,
    double StorageBudgetMegabytes);

public sealed record LiveQueryDto(string Id, string Sql, double Frequency = 1, double? RowsAffectedPerExecution = null)
{
    public LiveWorkloadQuery ToDomain() => new(Id, Sql, Frequency, RowsAffectedPerExecution);

    public SimulationQuery ToSimulation() => new(Id, Sql, Frequency);
}

/// <summary>Live recommendation: plans and statistics are captured from the target database.</summary>
public sealed record LiveRecommendRequest(IReadOnlyList<LiveQueryDto> Queries, double StorageBudgetMegabytes = 512, bool VerifyWithHypoPg = true);

public sealed record IndexKeyDto(string Column, bool Descending = false);

public sealed record IndexDefinitionDto(string Table, IReadOnlyList<IndexKeyDto> KeyColumns, IReadOnlyList<string>? IncludeColumns = null)
{
    public IndexCandidate ToDomain()
    {
        if (KeyColumns is null || KeyColumns.Count == 0)
        {
            throw new DomainException($"Index on '{Table}' needs at least one key column.");
        }

        return new IndexCandidate(
            RelationName.Parse(Table),
            KeyColumns.Select(k => new IndexKeyColumn(k.Column, k.Descending ? SortDirection.Descending : SortDirection.Ascending)),
            IncludeColumns);
    }
}

/// <summary>What-if simulation. When <see cref="Indexes"/> is empty the live advisor chooses the candidates.</summary>
public sealed record SimulationRequest(IReadOnlyList<LiveQueryDto> Queries, IReadOnlyList<IndexDefinitionDto>? Indexes = null, double StorageBudgetMegabytes = 512);

/// <summary>Shadow benchmark. When <see cref="Indexes"/> is empty the advisor's best set is benchmarked.</summary>
public sealed record BenchmarkRequest(
    IReadOnlyList<LiveQueryDto> Queries,
    IReadOnlyList<IndexDefinitionDto>? Indexes = null,
    double StorageBudgetMegabytes = 512,
    int Iterations = 5,
    int WarmupIterations = 1);

public sealed record TokenRequest(string ApiKey);

public static class RequestValidation
{
    public static long BudgetBytes(double megabytes)
    {
        if (!double.IsFinite(megabytes) || megabytes < 0)
        {
            throw new DomainException("storageBudgetMegabytes must be a non-negative number.");
        }

        return (long)(megabytes * 1024 * 1024);
    }

    public static void RequireUniqueIds(IReadOnlyList<SimulationQuery> queries)
    {
        ArgumentNullException.ThrowIfNull(queries);
        if (queries.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != queries.Count)
        {
            throw new DomainException("Query ids must be unique.");
        }
    }

    public static void RequireQueries<T>(IReadOnlyList<T>? queries)
    {
        if (queries is null || queries.Count == 0)
        {
            throw new DomainException("At least one query is required.");
        }
    }
}
