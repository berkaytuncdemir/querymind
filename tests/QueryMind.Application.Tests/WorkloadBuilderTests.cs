using QueryMind.Application.Parsing;
using QueryMind.Application.Plans;
using QueryMind.Application.Selection;
using QueryMind.Application.Tests.Support;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Tests;

public sealed class WorkloadBuilderTests
{
    private readonly WorkloadBuilder _builder = new(new ExplainJsonParser(), new SqlStatementInspector());

    [Fact]
    public void Builds_queries_with_kinds_targets_and_plans()
    {
        Workload workload = _builder.Build(new[]
        {
            new WorkloadQueryInput("read", "SELECT 1", 10),
            new WorkloadQueryInput("update", "UPDATE orders SET status = 'x' WHERE id = 1", 30, Fixture.Load("update_by_pk.json")),
            new WorkloadQueryInput("insert", "insert into audit_log values (1)", 60, Fixture.Load("insert_values.json")),
        });

        Assert.Equal(3, workload.Queries.Count);
        WorkloadQuery update = workload.Queries[1];
        Assert.Equal(StatementKind.Update, update.Kind);
        Assert.Equal(TestCatalog.Orders, update.TargetRelation);
        Assert.Equal(new[] { "status" }, update.UpdatedColumns);
        Assert.NotNull(update.Plan);
        Assert.Equal(0.9, workload.WriteRatio, 6);
        Assert.Single(workload.Reads);
        Assert.Equal(2, workload.Writes.Count());
    }

    [Fact]
    public void Rows_affected_come_from_the_modify_table_input()
    {
        Workload workload = _builder.Build(new[]
        {
            new WorkloadQueryInput("update", "UPDATE orders SET status = 'x' WHERE id = 1", 1, Fixture.Load("update_by_pk.json")),
            new WorkloadQueryInput("explicit", "DELETE FROM orders WHERE id < 100", 1, null, 99),
            new WorkloadQueryInput("unknown", "DELETE FROM orders WHERE id = 5", 1),
        });

        Assert.Equal(1, WorkloadCostModelBuilder.RowsAffected(workload.Queries[0]));
        Assert.Equal(99, WorkloadCostModelBuilder.RowsAffected(workload.Queries[1]));
        Assert.Equal(1, WorkloadCostModelBuilder.RowsAffected(workload.Queries[2]));
    }

    [Theory]
    [InlineData("q", "SELEC nonsense", 1, null)]
    [InlineData("q", "SELECT 1", 1, "{ not json")]
    [InlineData("q", "SELECT 1", 0, null)]
    [InlineData("q", "SELECT 1", double.NaN, null)]
    public void Invalid_queries_are_reported_with_their_id(string id, string sql, double frequency, string? explain)
    {
        InvalidWorkloadException error = Assert.Throws<InvalidWorkloadException>(() => _builder.Build(new[] { new WorkloadQueryInput(id, sql, frequency, explain) }));

        Assert.Contains("q", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_ids_and_empty_workloads_are_rejected()
    {
        Assert.Throws<InvalidWorkloadException>(() => _builder.Build(new[] { new WorkloadQueryInput("a", "SELECT 1", 1), new WorkloadQueryInput("a", "SELECT 2", 1) }));
        Assert.Throws<InvalidWorkloadException>(() => _builder.Build(Array.Empty<WorkloadQueryInput>()));
    }
}
