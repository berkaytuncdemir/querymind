using Microsoft.AspNetCore.Mvc;
using QueryMind.Api.Contracts;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Explanations;
using QueryMind.Application.Parsing;
using QueryMind.Application.Plans;
using QueryMind.Domain.Common;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Workloads;

namespace QueryMind.Api.Controllers;

[ApiController]
[Route("api/v1/plans")]
public sealed class PlansController : ControllerBase
{
    private readonly ExplainJsonParser _parser;
    private readonly PlanBottleneckDetector _detector;

    public PlansController(ExplainJsonParser parser, PlanBottleneckDetector detector)
    {
        _parser = parser;
        _detector = detector;
    }

    /// <summary>Parses EXPLAIN JSON into a plan graph with deterministic findings.</summary>
    [HttpPost("analyze")]
    public IActionResult Analyze(AnalyzePlanRequest request)
    {
        if (string.IsNullOrWhiteSpace(request?.ExplainJson))
        {
            return Problem(detail: "explainJson is required.", statusCode: StatusCodes.Status400BadRequest, title: "Invalid input");
        }

        return Ok(Describe(_parser.Parse(request.ExplainJson), request.ExplainJson));
    }

    /// <summary>Captures the plan of a statement from the target database.</summary>
    [HttpPost("capture")]
    public async Task<IActionResult> Capture(CapturePlanRequest request, [FromServices] IPlanSource plans, [FromServices] SqlStatementInspector inspector, CancellationToken cancellationToken)
    {
        string json = await CaptureAsync(request?.Sql, request?.Analyze ?? false, plans, inspector, cancellationToken).ConfigureAwait(false);
        return Ok(Describe(_parser.Parse(json), json));
    }

    /// <summary>Root-cause explanation and rewrite suggestions (LLM when configured, rule-based otherwise).</summary>
    [HttpPost("explain")]
    public async Task<IActionResult> Explain(
        ExplainPlanRequest request,
        [FromServices] IPlanExplanationProvider explanations,
        [FromServices] IPlanSource plans,
        [FromServices] SqlStatementInspector inspector,
        CancellationToken cancellationToken)
    {
        string? json = request?.ExplainJson;
        if (string.IsNullOrWhiteSpace(json))
        {
            json = await CaptureAsync(request?.Sql, request?.Analyze ?? false, plans, inspector, cancellationToken).ConfigureAwait(false);
        }

        QueryPlan plan = _parser.Parse(json);
        PlanExplanation explanation = await explanations.ExplainAsync(new PlanExplanationRequest(plan, request?.Sql), cancellationToken).ConfigureAwait(false);
        return Ok(explanation);
    }

    internal static async Task<string> CaptureAsync(string? sql, bool analyze, IPlanSource plans, SqlStatementInspector inspector, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new DomainException("Either sql or explainJson is required.");
        }

        if (analyze && inspector.Inspect(sql).Kind != StatementKind.Select)
        {
            throw new DomainException("EXPLAIN ANALYZE on the target database is only allowed for SELECT statements; use the shadow benchmark for writes.");
        }

        return await plans.ExplainAsync(sql, analyze, cancellationToken).ConfigureAwait(false);
    }

    private object Describe(QueryPlan plan, string json) => new
    {
        planningTimeMs = plan.PlanningTimeMs,
        executionTimeMs = plan.TotalExecutionTimeMs,
        isAnalyzed = plan.IsAnalyzed,
        totalCost = plan.Root.Estimate.TotalCost,
        graph = PlanGraph.Build(plan),
        findings = _detector.Analyze(plan),
        explainJson = json,
    };
}
