using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using QueryMind.Api.Contracts;
using QueryMind.Api.Hosting;
using QueryMind.Application.Advisor;
using QueryMind.Application.Live;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Api.Controllers;

[ApiController]
[Route("api/v1/advisor")]
public sealed class AdvisorController : ControllerBase
{
    /// <summary>Offline recommendation from caller-supplied plans and statistics.</summary>
    [HttpPost("recommend")]
    public IActionResult Recommend(RecommendRequest request, [FromServices] WorkloadBuilder builder, [FromServices] IndexAdvisor advisor)
    {
        RequestValidation.RequireQueries(request?.Queries);
        long budget = RequestValidation.BudgetBytes(request!.StorageBudgetMegabytes);
        Workload workload = builder.Build(request.Queries.Select(q => new WorkloadQueryInput(q.Id, q.Sql, q.Frequency, q.ExplainJson, q.RowsAffectedPerExecution)));
        var statistics = new StatisticsCatalog((request.Tables ?? []).Select(t => t.ToDomain()));
        return Ok(ReportMapper.Advisor(advisor.Recommend(workload, statistics, new AdvisorOptions(budget) { WritePenaltyWeight = RequestValidation.WritePenaltyWeight(request.WritePenaltyWeight) })));
    }

    /// <summary>Live recommendation: plans and statistics come from the target database, verified with HypoPG.</summary>
    [HttpPost("live")]
    [EnableRateLimiting(RateLimitingSetup.HeavyPolicy)]
    public async Task<IActionResult> Live(LiveRecommendRequest request, [FromServices] LiveWorkloadAdvisor advisor, CancellationToken cancellationToken)
    {
        RequestValidation.RequireQueries(request?.Queries);
        LiveAdvisorResult result = await advisor.RecommendAsync(
            new LiveAdvisorRequest(request!.Queries.Select(q => q.ToDomain()).ToList(), RequestValidation.BudgetBytes(request.StorageBudgetMegabytes), request.VerifyWithHypoPg, RequestValidation.WritePenaltyWeight(request.WritePenaltyWeight)),
            progress: null,
            cancellationToken).ConfigureAwait(false);
        return Ok(ReportMapper.Live(result));
    }
}
