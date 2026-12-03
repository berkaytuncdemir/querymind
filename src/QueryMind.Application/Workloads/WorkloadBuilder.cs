using QueryMind.Application.Parsing;
using QueryMind.Application.Plans;
using QueryMind.Domain.Common;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Workloads;

/// <summary>Raw description of one workload statement, e.g. from pg_stat_statements plus an EXPLAIN capture.</summary>
public sealed record WorkloadQueryInput(
    string Id,
    string Sql,
    double Frequency,
    string? ExplainJson = null,
    double? RowsAffectedPerExecution = null);

/// <summary>Raised when one statement of a workload cannot be understood.</summary>
public sealed class InvalidWorkloadException : Exception
{
    public InvalidWorkloadException()
    {
    }

    public InvalidWorkloadException(string message)
        : base(message)
    {
    }

    public InvalidWorkloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public InvalidWorkloadException(string queryId, string message, Exception innerException)
        : base($"Query '{queryId}': {message}", innerException)
    {
        QueryId = queryId;
    }

    public string? QueryId { get; }
}

/// <summary>Turns raw SQL + EXPLAIN JSON into a validated <see cref="Workload"/>.</summary>
public sealed class WorkloadBuilder
{
    private readonly ExplainJsonParser _parser;
    private readonly SqlStatementInspector _inspector;

    public WorkloadBuilder(ExplainJsonParser parser, SqlStatementInspector inspector)
    {
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
    }

    public Workload Build(IEnumerable<WorkloadQueryInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        try
        {
            return new Workload(inputs.Select(BuildQuery));
        }
        catch (DomainException ex)
        {
            throw new InvalidWorkloadException(ex.Message, ex);
        }
    }

    private WorkloadQuery BuildQuery(WorkloadQueryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        StatementInfo info;
        try
        {
            info = _inspector.Inspect(input.Sql);
        }
        catch (SqlSyntaxException ex)
        {
            throw new InvalidWorkloadException(input.Id, ex.Message, ex);
        }

        QueryPlan? plan = null;
        if (!string.IsNullOrWhiteSpace(input.ExplainJson))
        {
            try
            {
                plan = _parser.Parse(input.ExplainJson);
            }
            catch (ExplainParseException ex)
            {
                throw new InvalidWorkloadException(input.Id, ex.Message, ex);
            }
        }

        RelationName? target = info.TargetRelation;
        PlanNode? modify = plan?.Nodes.FirstOrDefault(n => n.Kind == PlanOperatorKind.ModifyTable && n.Relation is not null);
        if (modify?.Relation is not null)
        {
            target = modify.Relation;
        }

        try
        {
            return new WorkloadQuery(input.Id, input.Sql, info.Kind, input.Frequency, plan, target, info.UpdatedColumns, input.RowsAffectedPerExecution);
        }
        catch (DomainException ex)
        {
            throw new InvalidWorkloadException(input.Id, ex.Message, ex);
        }
    }
}
