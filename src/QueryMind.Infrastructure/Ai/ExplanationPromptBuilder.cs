using System.Globalization;
using System.Text;
using System.Text.Json;
using QueryMind.Application.Explanations;
using QueryMind.Domain.Plans;

namespace QueryMind.Infrastructure.Ai;

/// <summary>Builds the grounded prompt and the JSON schema for LLM plan explanations.</summary>
public sealed class ExplanationPromptBuilder
{
    public const string SchemaName = "plan_explanation";

    /// <summary>Plans larger than this are truncated (deepest nodes last) to keep the prompt bounded.</summary>
    public const int MaxPlanNodes = 300;

    public const int MaxSqlLength = 20_000;

    private const string SystemPrompt = """
        You are a senior PostgreSQL performance engineer inside QueryMind, an index and query optimization tool.
        You receive a SQL statement, its execution plan (EXPLAIN, possibly with ANALYZE and BUFFERS), deterministic
        findings produced by QueryMind's rule engine, and rewrite suggestions produced by its pattern engine.

        Explain why the statement is slow and how to fix it:
        - Ground every root cause in concrete plan evidence (node id, operator, rows, loops, time, buffers, filters).
          Use the node id from the plan listing; use -1 only when a cause is not tied to a single node.
        - Order root causes from most to least impactful. Severity is one of Info, Warning, Critical.
        - Rewrites must return exactly the same result set as the original statement. State in the rationale any
          precondition (for example NOT NULL columns) the equivalence depends on. Supporting DDL such as CREATE INDEX
          is allowed with isDdl=true; never propose statements that delete or modify data.
        - Prefer the deterministic findings when they are correct; you may refine, merge or correct them.
        - The summary is 2-4 sentences for a developer, without markdown.
        - Return an empty rewrites array when no safe rewrite exists.
        """;

    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["summary", "rootCauses", "rewrites"],
          "properties": {
            "summary": { "type": "string" },
            "rootCauses": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["code", "nodeId", "severity", "title", "explanation", "recommendation"],
                "properties": {
                  "code": { "type": "string" },
                  "nodeId": { "type": "integer" },
                  "severity": { "type": "string", "enum": ["Info", "Warning", "Critical"] },
                  "title": { "type": "string" },
                  "explanation": { "type": "string" },
                  "recommendation": { "type": "string" }
                }
              }
            },
            "rewrites": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["title", "sql", "rationale", "isDdl"],
                "properties": {
                  "title": { "type": "string" },
                  "sql": { "type": "string" },
                  "rationale": { "type": "string" },
                  "isDdl": { "type": "boolean" }
                }
              }
            }
          }
        }
        """).RootElement.Clone();

    public LlmPrompt Build(PlanExplanationRequest request, PlanExplanation deterministic)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(deterministic);
        var user = new StringBuilder();
        user.AppendLine("<sql>");
        user.AppendLine(string.IsNullOrWhiteSpace(request.Sql) ? "(not provided)" : Truncate(request.Sql.Trim(), MaxSqlLength));
        user.AppendLine("</sql>");
        user.AppendLine();
        user.AppendLine("<plan>");
        AppendPlan(user, request.Plan);
        user.AppendLine("</plan>");
        user.AppendLine();
        user.AppendLine("<rule_engine_findings>");
        if (deterministic.RootCauses.Count == 0)
        {
            user.AppendLine("(none)");
        }

        foreach (RootCause cause in deterministic.RootCauses)
        {
            user.Append(Invariant($"- [{cause.Severity}] {cause.Code} node={cause.NodeId?.ToString(CultureInfo.InvariantCulture) ?? "-1"}: "))
                .Append(cause.Explanation)
                .AppendLine();
        }

        user.AppendLine("</rule_engine_findings>");
        user.AppendLine();
        user.AppendLine("<pattern_rewrites>");
        if (deterministic.Rewrites.Count == 0)
        {
            user.AppendLine("(none)");
        }

        foreach (QueryRewrite rewrite in deterministic.Rewrites)
        {
            user.Append("- ").Append(rewrite.Title).Append(": ").AppendLine(rewrite.Sql);
        }

        user.AppendLine("</pattern_rewrites>");
        return new LlmPrompt(SystemPrompt, user.ToString(), Schema, SchemaName);
    }

    internal static void AppendPlan(StringBuilder text, QueryPlan plan)
    {
        if (plan.PlanningTimeMs is double planning)
        {
            text.AppendLine(Invariant($"Planning time: {planning:0.###} ms"));
        }

        if (plan.ExecutionTimeMs is double execution)
        {
            text.AppendLine(Invariant($"Execution time: {execution:0.###} ms"));
        }

        int written = 0;
        AppendNode(text, plan.Root, 0, ref written);
        if (written < plan.Nodes.Count)
        {
            text.AppendLine(Invariant($"... {plan.Nodes.Count - written} more node(s) omitted"));
        }
    }

    private static void AppendNode(StringBuilder text, PlanNode node, int depth, ref int written)
    {
        if (written >= MaxPlanNodes)
        {
            return;
        }

        written++;
        text.Append(' ', depth * 2)
            .Append(Invariant($"[{node.Id}] {PlanGraph.BuildLabel(node)} cost={node.Estimate.StartupCost:0.##}..{node.Estimate.TotalCost:0.##} rows={node.Estimate.Rows:0}"));
        if (node.Actual is { } actual)
        {
            text.Append(Invariant($" actual_time={actual.StartupTimeMs:0.###}..{actual.TotalTimeMs:0.###} actual_rows={actual.Rows:0} loops={actual.Loops:0}"));
        }

        if (node.Buffers.SharedAccessed > 0 || node.Buffers.TempRead > 0 || node.Buffers.TempWritten > 0)
        {
            text.Append(Invariant($" buffers(hit={node.Buffers.SharedHit} read={node.Buffers.SharedRead} temp_read={node.Buffers.TempRead} temp_written={node.Buffers.TempWritten})"));
        }

        AppendDetail(text, "index_cond", node.IndexCondition);
        AppendDetail(text, "filter", node.Filter);
        AppendDetail(text, "hash_cond", node.HashCondition);
        AppendDetail(text, "merge_cond", node.MergeCondition);
        AppendDetail(text, "join_filter", node.JoinFilter);
        if (node.RowsRemovedByFilter > 0)
        {
            text.Append(Invariant($" removed_by_filter={node.RowsRemovedByFilter:0}"));
        }

        if (node.SortKeys.Count > 0)
        {
            text.Append(" sort_key=").Append(string.Join(", ", node.SortKeys));
        }

        if (node.Sort is { } sort)
        {
            text.Append(Invariant($" sort_method={sort.Method} space={sort.SpaceUsedKb}kB/{sort.SpaceType}"));
        }

        if (node.Hash is { } hash)
        {
            text.Append(Invariant($" hash_batches={hash.Batches} original_batches={hash.OriginalBatches} peak_memory={hash.PeakMemoryKb}kB"));
        }

        text.AppendLine();
        foreach (PlanNode child in node.Children)
        {
            AppendNode(text, child, depth + 1, ref written);
        }
    }

    private static void AppendDetail(StringBuilder text, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            text.Append(' ').Append(name).Append('=').Append(value);
        }
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length] + " …";

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
