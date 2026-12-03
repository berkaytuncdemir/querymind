using System.Globalization;
using System.Text;
using QueryMind.Application.Plans;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Explanations;

/// <summary>
/// Deterministic explanation provider: turns detector findings plus a few cost-share rules into a root-cause report
/// and proposes pattern-based rewrites. Always available, needs no network, produces identical output for identical input.
/// </summary>
public sealed class RuleBasedPlanAnalyzer : IPlanExplanationProvider
{
    public const string ProviderName = "rule-based";

    /// <summary>A Sort or Hash Join whose own cost exceeds this share of the plan is reported as expensive.</summary>
    public const double ExpensiveOperatorShare = 0.3;

    private readonly PlanBottleneckDetector _detector;
    private readonly SqlRewriteAdvisor _rewrites;

    public RuleBasedPlanAnalyzer(PlanBottleneckDetector detector, SqlRewriteAdvisor rewrites)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _rewrites = rewrites ?? throw new ArgumentNullException(nameof(rewrites));
    }

    public string Name => ProviderName;

    public Task<PlanExplanation> ExplainAsync(PlanExplanationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Explain(request));
    }

    public PlanExplanation Explain(PlanExplanationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        QueryPlan plan = request.Plan;
        IReadOnlyList<PlanFinding> findings = _detector.Analyze(plan, request.QueryId);
        var causes = new List<RootCause>();
        foreach (PlanFinding finding in findings)
        {
            causes.Add(Describe(plan, finding));
        }

        causes.AddRange(ExpensiveOperators(plan, findings));
        List<RootCause> ordered = causes
            .OrderByDescending(c => c.Severity)
            .ThenBy(c => c.NodeId ?? int.MaxValue)
            .ThenBy(c => c.Code, StringComparer.Ordinal)
            .ToList();

        IReadOnlyList<QueryRewrite> rewrites = string.IsNullOrWhiteSpace(request.Sql)
            ? Array.Empty<QueryRewrite>()
            : _rewrites.Suggest(request.Sql, plan);

        return new PlanExplanation(ProviderName, IsAiGenerated: false, Summarize(plan, ordered, rewrites), ordered, rewrites, findings);
    }

    private static RootCause Describe(QueryPlan plan, PlanFinding finding)
    {
        PlanNode node = plan.GetNode(finding.NodeId);
        string label = PlanGraph.BuildLabel(node);
        string relation = node.Relation?.QualifiedName ?? "the table";
        string code = finding.Code.ToString();
        return finding.Code switch
        {
            FindingCode.SelectiveSequentialScan => new RootCause(code, node.Id, finding.Severity,
                $"Full table scan for a selective filter on {relation}",
                finding.Message + $" Filter: {node.Filter}.",
                $"Create a B-tree index on the equality columns first, then range/sort columns of the filter on {relation} (the index advisor ranks the exact candidates)."),
            FindingCode.RepeatedSequentialScan => new RootCause(code, node.Id, finding.Severity,
                $"Nested loop rescans {relation} for every outer row",
                finding.Message,
                $"Index the join key of {relation} so each loop becomes an index lookup, or let the planner use a hash join by fixing row estimates."),
            FindingCode.RowEstimateMismatch => new RootCause(code, node.Id, finding.Severity,
                $"Planner misestimates the row count of {label}",
                finding.Message + " Wrong cardinalities lead to the wrong join order, join method and memory sizing.",
                "Run ANALYZE, raise the column statistics target (ALTER TABLE … ALTER COLUMN … SET STATISTICS 1000) or create extended statistics (CREATE STATISTICS) for correlated columns."),
            FindingCode.SortSpilledToDisk => new RootCause(code, node.Id, finding.Severity,
                "Sort spills to disk",
                finding.Message,
                "Provide the order with an index on the sort keys (also allows Limit to stop early) or raise work_mem for this query."),
            FindingCode.HashSpilledToDisk => new RootCause(code, node.Id, finding.Severity,
                "Hash join build side does not fit in memory",
                finding.Message,
                "Filter the build side earlier, join on fewer/narrower columns or raise work_mem / hash_mem_multiplier."),
            FindingCode.LossyBitmapHeapScan => new RootCause(code, node.Id, finding.Severity,
                "Bitmap heap scan became lossy",
                finding.Message,
                "Raise work_mem so the bitmap stays exact, or use a more selective (multi-column) index."),
            FindingCode.TempFileIo => new RootCause(code, node.Id, finding.Severity,
                $"{label} uses temporary files",
                finding.Message,
                "Check work_mem and whether the operator can be avoided with an index that provides order or grouping."),
            FindingCode.LowCacheHitRatio => new RootCause(code, node.Id, finding.Severity,
                "Most data is read from outside shared buffers",
                finding.Message,
                "Reduce the pages touched (selective or covering indexes) or size shared_buffers for the working set."),
            FindingCode.DominantNode => new RootCause(code, node.Id, finding.Severity,
                $"{label} dominates the runtime",
                finding.Message,
                "Focus tuning on this operator first: its inputs, filters and access path determine the total runtime."),
            FindingCode.NonSargablePredicate => new RootCause(code, node.Id, finding.Severity,
                "Predicate wraps the column in a function or cast",
                finding.Message,
                "Rewrite the predicate to compare the raw column (see the suggested rewrites) or create a matching expression index."),
            _ => new RootCause(code, node.Id, finding.Severity, label, finding.Message, "Inspect this operator."),
        };
    }

    private static IEnumerable<RootCause> ExpensiveOperators(QueryPlan plan, IReadOnlyList<PlanFinding> findings)
    {
        double total = plan.Root.Estimate.TotalCost;
        if (total <= 0)
        {
            yield break;
        }

        var spilled = new HashSet<int>(findings
            .Where(f => f.Code is FindingCode.SortSpilledToDisk or FindingCode.HashSpilledToDisk)
            .Select(f => f.NodeId));
        foreach (PlanNode node in plan.Nodes)
        {
            double share = node.ExclusiveEstimatedCost / total;
            if (share < ExpensiveOperatorShare || spilled.Contains(node.Id))
            {
                continue;
            }

            if (node.Kind == PlanOperatorKind.Sort)
            {
                string keys = node.SortKeys.Count > 0 ? string.Join(", ", node.SortKeys) : "the sort keys";
                yield return new RootCause("ExpensiveSort", node.Id, share >= 0.6 ? FindingSeverity.Warning : FindingSeverity.Info,
                    "Explicit sort is a large part of the plan cost",
                    Format("The Sort on {0} accounts for {1:0.#}% of the estimated plan cost ({2:0.##} of {3:0.##}).", keys, share * 100, node.ExclusiveEstimatedCost, total),
                    Format("An index ordered by {0} returns rows pre-sorted; combined with LIMIT the scan can stop after the first rows.", keys));
            }
            else if (node.Kind == PlanOperatorKind.HashJoin)
            {
                yield return new RootCause("ExpensiveHashJoin", node.Id, share >= 0.6 ? FindingSeverity.Warning : FindingSeverity.Info,
                    "Hash join is a large part of the plan cost",
                    Format("{0} on {1} accounts for {2:0.#}% of the estimated plan cost.", PlanGraph.BuildLabel(node), node.HashCondition ?? "its join keys", share * 100),
                    "Reduce both inputs as early as possible; when one side is small and selective, an index on the other side's join key enables a cheaper nested loop.");
            }
        }
    }

    private static string Summarize(QueryPlan plan, IReadOnlyList<RootCause> causes, IReadOnlyList<QueryRewrite> rewrites)
    {
        var summary = new StringBuilder();
        summary.Append(Format("Estimated plan cost {0:0.##}", plan.Root.Estimate.TotalCost));
        if (plan.TotalExecutionTimeMs is double ms)
        {
            summary.Append(Format(", measured execution {0:0.###} ms", ms));
        }

        summary.Append(Format(" across {0} plan nodes. ", plan.Nodes.Count));
        PlanNode heaviest = plan.Nodes.MaxBy(n => n.ExclusiveTimeMs ?? n.ExclusiveEstimatedCost)!;
        summary.Append("The most expensive operator is ").Append(PlanGraph.BuildLabel(heaviest)).Append(". ");
        if (causes.Count == 0)
        {
            summary.Append("No performance anti-patterns were detected.");
        }
        else
        {
            int critical = causes.Count(c => c.Severity == FindingSeverity.Critical);
            int warnings = causes.Count(c => c.Severity == FindingSeverity.Warning);
            summary.Append(Format("{0} issue(s) found ({1} critical, {2} warning). Main root cause: {3}.", causes.Count, critical, warnings, causes[0].Title));
        }

        if (rewrites.Count > 0)
        {
            summary.Append(Format(" {0} rewrite suggestion(s) available.", rewrites.Count));
        }

        return summary.ToString();
    }

    private static string Format(string format, params object[] arguments) => string.Format(CultureInfo.InvariantCulture, format, arguments);
}
