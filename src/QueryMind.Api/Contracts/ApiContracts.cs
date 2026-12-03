using QueryMind.Domain.Common;
using QueryMind.Domain.Statistics;

namespace QueryMind.Api.Contracts;

public sealed record AnalyzePlanRequest(string ExplainJson);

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

public sealed record RecommendRequest(
    IReadOnlyList<WorkloadQueryDto> Queries,
    IReadOnlyList<TableStatisticsDto> Tables,
    double StorageBudgetMegabytes);
