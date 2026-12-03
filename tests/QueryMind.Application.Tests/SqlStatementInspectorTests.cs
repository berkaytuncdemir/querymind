using QueryMind.Application.Parsing;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Tests;

public sealed class SqlStatementInspectorTests
{
    private readonly SqlStatementInspector _inspector = new();

    [Theory]
    [InlineData("SELECT * FROM orders", StatementKind.Select)]
    [InlineData("  -- comment\n select 1", StatementKind.Select)]
    [InlineData("(SELECT 1) UNION (SELECT 2)", StatementKind.Select)]
    [InlineData("VALUES (1), (2)", StatementKind.Select)]
    [InlineData("WITH recent AS (SELECT * FROM orders WHERE id > 5) SELECT * FROM recent", StatementKind.Select)]
    [InlineData("WITH RECURSIVE t(n) AS (VALUES (1) UNION ALL SELECT n+1 FROM t) SELECT n FROM t", StatementKind.Select)]
    [InlineData("WITH moved AS (DELETE FROM a RETURNING *) INSERT INTO b SELECT * FROM moved", StatementKind.Insert)]
    public void Detects_statement_kind(string sql, StatementKind expected)
    {
        Assert.Equal(expected, _inspector.Inspect(sql).Kind);
    }

    [Fact]
    public void Insert_target_is_parsed_with_schema()
    {
        StatementInfo info = _inspector.Inspect("INSERT INTO audit.\"Log Entries\" (a) VALUES ($1)");

        Assert.Equal(StatementKind.Insert, info.Kind);
        Assert.Equal("audit", info.TargetRelation!.Schema);
        Assert.Equal("Log Entries", info.TargetRelation.Name);
    }

    [Fact]
    public void Delete_target_defaults_to_public_schema()
    {
        StatementInfo info = _inspector.Inspect("DELETE FROM ONLY Sessions WHERE expires_at < now()");

        Assert.Equal(StatementKind.Delete, info.Kind);
        Assert.Equal("public.sessions", info.TargetRelation!.QualifiedName);
    }

    [Fact]
    public void Update_reports_assigned_columns()
    {
        StatementInfo info = _inspector.Inspect(
            "UPDATE orders o SET status = 'shipped', updated_at = now(), total = coalesce(total, 0) + 1, (a, b) = (1, 2), tags[1] = 'x' FROM customers c WHERE o.id = $1");

        Assert.Equal(StatementKind.Update, info.Kind);
        Assert.Equal("public.orders", info.TargetRelation!.QualifiedName);
        Assert.Equal(new[] { "status", "updated_at", "total", "a", "b", "tags" }, info.UpdatedColumns);
    }

    [Theory]
    [InlineData("MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN DELETE")]
    [InlineData("CREATE INDEX ON t (a)")]
    [InlineData("UPDATE t WHERE a = 1")]
    [InlineData("INSERT t VALUES (1)")]
    [InlineData(";")]
    public void Rejects_unsupported_statements(string sql)
    {
        Assert.Throws<SqlSyntaxException>(() => _inspector.Inspect(sql));
    }
}
