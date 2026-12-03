using QueryMind.Api.Contracts;
using QueryMind.Application.Advisor;
using QueryMind.Application.Plans;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Api.Endpoints;

public static class AnalysisEndpoints
{
    public static IEndpointRouteBuilder MapQueryMindEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        RouteGroupBuilder api = app.MapGroup("/api/v1");
        api.MapPost("/plans/analyze", AnalyzePlan);
        api.MapPost("/advisor/recommend", Recommend);
        return app;
    }

    private static IResult AnalyzePlan(AnalyzePlanRequest request, ExplainJsonParser parser, PlanBottleneckDetector detector)
    {
        if (string.IsNullOrWhiteSpace(request.ExplainJson))
        {
            return Results.Problem("explainJson is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        QueryPlan plan = parser.Parse(request.ExplainJson);
        return Results.Ok(new
        {
            planningTimeMs = plan.PlanningTimeMs,
            executionTimeMs = plan.TotalExecutionTimeMs,
            isAnalyzed = plan.IsAnalyzed,
            graph = PlanGraph.Build(plan),
            findings = detector.Analyze(plan),
        });
    }

    private static IResult Recommend(RecommendRequest request, WorkloadBuilder builder, IndexAdvisor advisor)
    {
        if (request.Queries is null || request.Queries.Count == 0)
        {
            return Results.Problem("At least one query is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (request.StorageBudgetMegabytes < 0 || !double.IsFinite(request.StorageBudgetMegabytes))
        {
            return Results.Problem("storageBudgetMegabytes must be a non-negative number.", statusCode: StatusCodes.Status400BadRequest);
        }

        Workload workload = builder.Build(request.Queries.Select(q => new WorkloadQueryInput(q.Id, q.Sql, q.Frequency, q.ExplainJson, q.RowsAffectedPerExecution)));
        var statistics = new StatisticsCatalog((request.Tables ?? Array.Empty<TableStatisticsDto>()).Select(t => t.ToDomain()));
        long budget = (long)(request.StorageBudgetMegabytes * 1024 * 1024);
        IndexAdvisorReport report = advisor.Recommend(workload, statistics, new AdvisorOptions(budget));
        return Results.Ok(new
        {
            report.BaselineWorkloadCost,
            report.OptimizedWorkloadCost,
            report.ImprovementPercent,
            report.ReadGain,
            report.WritePenalty,
            recommendations = report.Recommendations.Select(r => new
            {
                index = r.Candidate.Name,
                definition = r.Candidate.CanonicalKey,
                r.CreateIndexSql,
                r.HypotheticalIndexSql,
                r.EstimatedSizeBytes,
                r.MarginalNetBenefit,
                origins = r.Origins.ToString(),
                r.SourceQueryIds,
            }),
            candidates = report.CandidateScores.Select(s => new
            {
                definition = s.Profile.Candidate.CanonicalKey,
                sizeBytes = s.Profile.SizeBytes,
                s.ReadGain,
                s.WritePenalty,
                s.NetBenefit,
                s.NetBenefitPerMegabyte,
                s.Selected,
            }),
            strategies = report.Selection.Alternatives.Select(a => new
            {
                a.Strategy,
                netBenefit = a.Evaluation.NetBenefit,
                sizeBytes = a.Evaluation.SizeBytes,
                indexes = a.Evaluation.Selected.Select(i => report.CandidateScores.First(s => s.Profile.Index == i).Profile.Candidate.CanonicalKey),
                a.Steps,
            }),
            winningStrategy = report.Selection.Best.Strategy,
            queries = report.QueryEffects.Select(q => new
            {
                q.QueryId,
                kind = q.Kind.ToString(),
                q.Frequency,
                q.BaselineCost,
                q.NewCost,
                q.ReadGain,
                q.WritePenalty,
                q.ImprovementPercent,
            }),
            skipped = report.SkippedCandidates,
            report.Findings,
        });
    }
}
