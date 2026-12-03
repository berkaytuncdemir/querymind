using QueryMind.Application.Plans;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Explanations;

public sealed record PlanExplanationRequest(QueryPlan Plan, string? Sql = null, string? QueryId = null);

/// <summary>A diagnosed root cause of slowness, tied to a plan node when possible.</summary>
public sealed record RootCause(string Code, int? NodeId, FindingSeverity Severity, string Title, string Explanation, string Recommendation);

/// <summary>An alternative formulation of the statement (or a supporting DDL statement).</summary>
public sealed record QueryRewrite(string Title, string Sql, string Rationale, bool IsDdl = false);

/// <summary>Human-readable diagnosis of a plan.</summary>
public sealed record PlanExplanation(
    string Provider,
    bool IsAiGenerated,
    string Summary,
    IReadOnlyList<RootCause> RootCauses,
    IReadOnlyList<QueryRewrite> Rewrites,
    IReadOnlyList<PlanFinding> Findings,
    string? FallbackReason = null);

/// <summary>Explains plans in plain language and proposes rewrites.</summary>
public interface IPlanExplanationProvider
{
    string Name { get; }

    Task<PlanExplanation> ExplainAsync(PlanExplanationRequest request, CancellationToken cancellationToken);
}
