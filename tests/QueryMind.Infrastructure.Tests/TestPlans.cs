using QueryMind.Application.Explanations;
using QueryMind.Application.Plans;
using QueryMind.Domain.Plans;

namespace QueryMind.Infrastructure.Tests;

internal static class TestPlans
{
    public const string SeqScanJson = """
        [{"Plan": {"Node Type": "Seq Scan", "Relation Name": "orders", "Alias": "orders",
          "Startup Cost": 0.00, "Total Cost": 23334.00, "Plan Rows": 9, "Plan Width": 14,
          "Actual Startup Time": 0.4, "Actual Total Time": 61.4, "Actual Rows": 11, "Actual Loops": 1,
          "Filter": "(orders.customer_id = 42)", "Rows Removed by Filter": 999989,
          "Shared Hit Blocks": 2112, "Shared Read Blocks": 6222},
          "Planning Time": 0.15, "Triggers": [], "Execution Time": 61.5}]
        """;

    public static QueryPlan SeqScan() => new ExplainJsonParser().Parse(SeqScanJson);

    public static RuleBasedPlanAnalyzer Rules() => new(new PlanBottleneckDetector(), new SqlRewriteAdvisor());

    public static PlanExplanationRequest Request() => new(SeqScan(), "SELECT * FROM orders WHERE customer_id = 42");
}
