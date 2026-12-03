using QueryMind.Domain.Common;
using QueryMind.Domain.Plans;

namespace QueryMind.Domain.Workloads;

/// <summary>A statement of the workload with its execution frequency and (optionally) its EXPLAIN plan.</summary>
public sealed class WorkloadQuery
{
    public WorkloadQuery(
        string id,
        string sql,
        StatementKind kind,
        double frequency,
        QueryPlan? plan = null,
        RelationName? targetRelation = null,
        IReadOnlyList<string>? updatedColumns = null,
        double? rowsAffectedPerExecution = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new DomainException("Workload query id must not be empty.");
        }

        ArgumentNullException.ThrowIfNull(sql);
        if (!double.IsFinite(frequency) || frequency <= 0)
        {
            throw new DomainException($"Frequency of query '{id}' must be a positive finite number.");
        }

        if (kind != StatementKind.Select && targetRelation is null)
        {
            throw new DomainException($"Write query '{id}' must name its target relation.");
        }

        if (rowsAffectedPerExecution is < 0 || (rowsAffectedPerExecution is double rows && !double.IsFinite(rows)))
        {
            throw new DomainException($"Rows affected by query '{id}' must be a non-negative finite number.");
        }

        Id = id;
        Sql = sql;
        Kind = kind;
        Frequency = frequency;
        Plan = plan;
        TargetRelation = targetRelation;
        UpdatedColumns = updatedColumns;
        RowsAffectedPerExecution = rowsAffectedPerExecution;
    }

    public string Id { get; }

    public string Sql { get; }

    public StatementKind Kind { get; }

    /// <summary>Executions per observation window (e.g. per hour, from pg_stat_statements.calls).</summary>
    public double Frequency { get; }

    public QueryPlan? Plan { get; }

    /// <summary>Table modified by INSERT / UPDATE / DELETE.</summary>
    public RelationName? TargetRelation { get; }

    /// <summary>Columns assigned by an UPDATE; null when unknown (treated pessimistically as non-HOT).</summary>
    public IReadOnlyList<string>? UpdatedColumns { get; }

    /// <summary>Rows written per execution; null to derive from the plan.</summary>
    public double? RowsAffectedPerExecution { get; }

    public bool IsWrite => Kind != StatementKind.Select;
}
