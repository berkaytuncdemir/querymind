using QueryMind.Application.Explanations;
using QueryMind.Application.Plans;
using QueryMind.Application.Tests.Support;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Tests;

public sealed class SqlRewriteAdvisorTests
{
    private readonly SqlRewriteAdvisor _advisor = new();

    [Fact]
    public void Not_in_subquery_becomes_not_exists()
    {
        QueryRewrite rewrite = Assert.Single(_advisor.Suggest(
            "SELECT o.id FROM orders o WHERE o.customer_id NOT IN (SELECT b.customer_id FROM blocked b WHERE b.active);"));

        Assert.Equal(
            "SELECT o.id FROM orders o WHERE NOT EXISTS (SELECT 1 FROM blocked b WHERE b.customer_id = o.customer_id AND (b.active))",
            rewrite.Sql);
        Assert.Contains("NULL", rewrite.Rationale, StringComparison.Ordinal);
        Assert.False(rewrite.IsDdl);
    }

    [Fact]
    public void Not_in_without_alias_uses_a_generated_alias()
    {
        QueryRewrite rewrite = Assert.Single(_advisor.Suggest("SELECT * FROM t WHERE x NOT IN (SELECT y FROM u)"));

        Assert.Equal("SELECT * FROM t WHERE NOT EXISTS (SELECT 1 FROM u sub WHERE sub.y = x)", rewrite.Sql);
    }

    [Theory]
    [InlineData("SELECT * FROM orders WHERE created_at::date = '2024-03-01'")]
    [InlineData("SELECT * FROM orders WHERE date(created_at) = '2024-03-01'")]
    [InlineData("SELECT * FROM orders WHERE created_at::date = DATE '2024-03-01'")]
    public void Date_cast_becomes_half_open_range(string sql)
    {
        QueryRewrite rewrite = _advisor.Suggest(sql).Single(r => r.Title.Contains("sargable", StringComparison.Ordinal));

        Assert.Equal("SELECT * FROM orders WHERE created_at >= DATE '2024-03-01' AND created_at < DATE '2024-03-01' + 1", rewrite.Sql);
    }

    [Fact]
    public void Large_offset_becomes_keyset_pagination()
    {
        QueryRewrite rewrite = Assert.Single(_advisor.Suggest("SELECT id, total FROM orders WHERE status = 'paid' ORDER BY id DESC LIMIT 50 OFFSET 100000"));

        Assert.Equal("SELECT id, total FROM orders WHERE status = 'paid' AND id < $1 ORDER BY id DESC LIMIT 50", rewrite.Sql);
        Assert.Contains("100,000", rewrite.Rationale, StringComparison.Ordinal);
    }

    [Fact]
    public void Keyset_rewrite_adds_where_when_missing_and_ignores_small_offsets()
    {
        Assert.Equal(
            "SELECT id FROM orders WHERE created_at > $1 ORDER BY created_at LIMIT 10",
            Assert.Single(_advisor.Suggest("SELECT id FROM orders ORDER BY created_at LIMIT 10 OFFSET 5000")).Sql);
        Assert.Empty(_advisor.Suggest("SELECT id FROM orders ORDER BY created_at LIMIT 10 OFFSET 20"));
    }

    [Fact]
    public void Select_star_is_expanded_from_verbose_output()
    {
        QueryPlan plan = new ExplainJsonParser().Parse(Fixture.Load("order_limit.json"));

        QueryRewrite rewrite = Assert.Single(_advisor.Suggest("SELECT * FROM orders o ORDER BY created_at DESC LIMIT 20", plan));

        Assert.Equal("SELECT o.id, o.created_at, o.total FROM orders o ORDER BY created_at DESC LIMIT 20", rewrite.Sql);
        Assert.Empty(_advisor.Suggest("SELECT * FROM orders o ORDER BY created_at DESC LIMIT 20"));
    }

    [Fact]
    public void Function_on_column_and_leading_wildcards_suggest_indexes()
    {
        IReadOnlyList<QueryRewrite> rewrites = _advisor.Suggest("SELECT id FROM customers WHERE lower(email) = 'a@b.c' OR name LIKE '%son'");

        Assert.Equal(2, rewrites.Count);
        Assert.All(rewrites, r => Assert.True(r.IsDdl));
        Assert.Equal("CREATE INDEX CONCURRENTLY ON customers (lower(email))", rewrites[0].Sql);
        Assert.Contains("USING gin (name gin_trgm_ops)", rewrites[1].Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Clean_statements_produce_no_rewrites()
    {
        Assert.Empty(_advisor.Suggest("SELECT id, total FROM orders WHERE customer_id = 42"));
        Assert.Throws<ArgumentException>(() => _advisor.Suggest(" "));
    }
}

public sealed class RuleBasedPlanAnalyzerTests
{
    private readonly RuleBasedPlanAnalyzer _analyzer = new(new PlanBottleneckDetector(), new SqlRewriteAdvisor());
    private readonly ExplainJsonParser _parser = new();

    [Fact]
    public async Task Selective_scan_is_the_main_root_cause()
    {
        QueryPlan plan = _parser.Parse(Fixture.Load("seq_scan_filter.json"));

        PlanExplanation explanation = await _analyzer.ExplainAsync(new PlanExplanationRequest(plan, "SELECT * FROM orders WHERE customer_id = 42", "q1"), CancellationToken.None);

        Assert.Equal(RuleBasedPlanAnalyzer.ProviderName, explanation.Provider);
        Assert.False(explanation.IsAiGenerated);
        RootCause first = explanation.RootCauses[0];
        Assert.Equal(nameof(FindingCode.SelectiveSequentialScan), first.Code);
        Assert.Contains("index", first.Recommendation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Main root cause", explanation.Summary, StringComparison.Ordinal);
        Assert.All(explanation.Findings, f => Assert.Equal("q1", f.QueryId));
        Assert.Equal(explanation.RootCauses.OrderByDescending(c => c.Severity).Select(c => c.Severity), explanation.RootCauses.Select(c => c.Severity));
    }

    [Fact]
    public void Every_detector_code_has_a_human_explanation()
    {
        foreach (string fixture in new[] { "seq_scan_filter.json", "hash_join.json", "nested_loop_parallel.json", "bitmap_sort_spill.json", "order_limit.json" })
        {
            QueryPlan plan = _parser.Parse(Fixture.Load(fixture));
            PlanExplanation explanation = _analyzer.Explain(new PlanExplanationRequest(plan));
            Assert.Equal(explanation.Findings.Count, explanation.RootCauses.Count(c => Enum.TryParse<FindingCode>(c.Code, out _)));
            Assert.All(explanation.RootCauses, c =>
            {
                Assert.False(string.IsNullOrWhiteSpace(c.Title));
                Assert.False(string.IsNullOrWhiteSpace(c.Recommendation));
            });
            Assert.Empty(explanation.Rewrites);
        }
    }

    [Fact]
    public void Expensive_sort_and_hash_join_are_reported_from_cost_shares()
    {
        const string json = """
            [{"Plan": {"Node Type": "Sort", "Startup Cost": 900, "Total Cost": 1000, "Plan Rows": 1000, "Plan Width": 8,
              "Sort Key": ["o.created_at"],
              "Plans": [{"Node Type": "Hash Join", "Parent Relationship": "Outer", "Join Type": "Inner", "Startup Cost": 10, "Total Cost": 400, "Plan Rows": 1000, "Plan Width": 8,
                "Hash Cond": "(o.customer_id = c.id)",
                "Plans": [
                  {"Node Type": "Seq Scan", "Parent Relationship": "Outer", "Relation Name": "orders", "Alias": "o", "Startup Cost": 0, "Total Cost": 50, "Plan Rows": 1000, "Plan Width": 8},
                  {"Node Type": "Hash", "Parent Relationship": "Inner", "Startup Cost": 5, "Total Cost": 5, "Plan Rows": 10, "Plan Width": 4,
                    "Plans": [{"Node Type": "Seq Scan", "Parent Relationship": "Outer", "Relation Name": "customers", "Alias": "c", "Startup Cost": 0, "Total Cost": 5, "Plan Rows": 10, "Plan Width": 4}]}
                ]}]}}]
            """;

        PlanExplanation explanation = _analyzer.Explain(new PlanExplanationRequest(_parser.Parse(json)));

        RootCause sort = explanation.RootCauses.Single(c => c.Code == "ExpensiveSort");
        Assert.Equal(FindingSeverity.Warning, sort.Severity);
        Assert.Contains("o.created_at", sort.Recommendation, StringComparison.Ordinal);
        RootCause join = explanation.RootCauses.Single(c => c.Code == "ExpensiveHashJoin");
        Assert.Equal(FindingSeverity.Info, join.Severity);
        Assert.Contains("o.customer_id = c.id", join.Explanation, StringComparison.Ordinal);
        Assert.Contains("Estimated plan cost 1000", explanation.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Clean_plan_reports_no_issues()
    {
        QueryPlan plan = _parser.Parse(Fixture.Load("update_by_pk.json"));

        PlanExplanation explanation = _analyzer.Explain(new PlanExplanationRequest(plan, "UPDATE orders SET status = 'paid' WHERE id = 1"));

        Assert.Empty(explanation.RootCauses);
        Assert.Contains("No performance anti-patterns", explanation.Summary, StringComparison.Ordinal);
    }
}
