using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using QueryMind.Api.Contracts;
using QueryMind.Api.Hosting;
using QueryMind.Api.Jobs;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Advisor;
using QueryMind.Application.Benchmarking;
using QueryMind.Application.Live;
using QueryMind.Application.Seeding;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;

namespace QueryMind.Api.Controllers;

/// <summary>Starts HypoPG what-if simulations as background jobs (progress on SignalR: <c>simulation.progress</c>).</summary>
[ApiController]
[Route("api/v1/simulations")]
public sealed class SimulationsController : ControllerBase
{
    private readonly JobManager _jobs;

    public SimulationsController(JobManager jobs)
    {
        _jobs = jobs;
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitingSetup.HeavyPolicy)]
    [ProducesResponseType<JobSnapshot>(StatusCodes.Status202Accepted)]
    public IActionResult Start(SimulationRequest request)
    {
        RequestValidation.RequireQueries(request?.Queries);
        List<SimulationQuery> queries = request!.Queries.Select(q => q.ToSimulation()).ToList();
        IReadOnlyList<IndexCandidate> explicitIndexes = ReportMapper.Candidates(request.Indexes);
        long budget = RequestValidation.BudgetBytes(request.StorageBudgetMegabytes);
        double weight = RequestValidation.WritePenaltyWeight(request.WritePenaltyWeight);
        List<LiveWorkloadQuery> live = request.Queries.Select(q => q.ToDomain()).ToList();
        RequestValidation.RequireUniqueIds(queries);

        JobSnapshot job = _jobs.Enqueue(JobKind.WhatIfSimulation, User.Identity?.Name ?? "anonymous", async (services, progress, ct) =>
        {
            IReadOnlyList<IndexCandidate> candidates = explicitIndexes.Count > 0
                ? explicitIndexes
                : (await JobSupport.AdvisorAsync(services, live, budget, weight, progress, ct).ConfigureAwait(false)).Recommendations.Select(r => r.Candidate).ToList();
            WhatIfSimulationReport report = await services.GetRequiredService<IWhatIfSimulator>()
                .SimulateAsync(new WhatIfSimulationRequest(queries, candidates), new ProgressRange(progress, explicitIndexes.Count > 0 ? 0 : 20, 100), ct)
                .ConfigureAwait(false);
            return new JobResult(ReportKind.WhatIfSimulation, $"What-if: {queries.Count} queries, {candidates.Count} indexes", ReportMapper.WhatIf(report));
        });
        return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { id = job.Id }, job);
    }
}

/// <summary>Starts shadow benchmarks as background jobs (progress on SignalR: <c>benchmark.progress</c>).</summary>
[ApiController]
[Route("api/v1/benchmarks")]
public sealed class BenchmarksController : ControllerBase
{
    private readonly JobManager _jobs;

    public BenchmarksController(JobManager jobs)
    {
        _jobs = jobs;
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitingSetup.HeavyPolicy)]
    [ProducesResponseType<JobSnapshot>(StatusCodes.Status202Accepted)]
    public IActionResult Start(BenchmarkRequest request)
    {
        RequestValidation.RequireQueries(request?.Queries);
        List<SimulationQuery> queries = request!.Queries.Select(q => q.ToSimulation()).ToList();
        IReadOnlyList<IndexCandidate> explicitIndexes = ReportMapper.Candidates(request.Indexes);
        long budget = RequestValidation.BudgetBytes(request.StorageBudgetMegabytes);
        double weight = RequestValidation.WritePenaltyWeight(request.WritePenaltyWeight);
        List<LiveWorkloadQuery> live = request.Queries.Select(q => q.ToDomain()).ToList();
        RequestValidation.RequireUniqueIds(queries);
        int iterations = request.Iterations;
        int warmup = request.WarmupIterations;
        if (iterations is < 1 or > ShadowBenchmarkRequest.MaxIterations || warmup is < 0 or > ShadowBenchmarkRequest.MaxIterations)
        {
            throw new DomainException($"iterations must be in [1, {ShadowBenchmarkRequest.MaxIterations}] and warmupIterations in [0, {ShadowBenchmarkRequest.MaxIterations}].");
        }

        // Pipeline streamed as benchmark.progress: [advisor] → HypoPG what-if → shadow build + measurements.
        JobSnapshot job = _jobs.Enqueue(JobKind.ShadowBenchmark, User.Identity?.Name ?? "anonymous", async (services, progress, ct) =>
        {
            IndexAdvisorReport? advisor = null;
            IReadOnlyList<IndexCandidate> indexes = explicitIndexes;
            if (indexes.Count == 0)
            {
                advisor = await JobSupport.AdvisorAsync(services, live, budget, weight, progress, ct).ConfigureAwait(false);
                indexes = advisor.Recommendations.Select(r => r.Candidate).ToList();
            }

            double start = explicitIndexes.Count > 0 ? 0 : 20;
            WhatIfSimulationReport whatIf = await services.GetRequiredService<IWhatIfSimulator>()
                .SimulateAsync(new WhatIfSimulationRequest(queries, indexes), new ProgressRange(progress, start, start + 20), ct)
                .ConfigureAwait(false);
            ShadowBenchmarkReport report = await services.GetRequiredService<IShadowBenchmarkRunner>()
                .RunAsync(new ShadowBenchmarkRequest(queries, indexes, iterations, warmup), new ProgressRange(progress, start + 20, 100), ct)
                .ConfigureAwait(false);
            return new JobResult(ReportKind.ShadowBenchmark, $"Shadow benchmark: {queries.Count} queries, {indexes.Count} indexes", ReportMapper.Benchmark(report, whatIf, advisor));
        });
        return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { id = job.Id }, job);
    }
}

[ApiController]
[Route("api/v1/jobs")]
public sealed class JobsController : ControllerBase
{
    private readonly JobManager _jobs;

    public JobsController(JobManager jobs)
    {
        _jobs = jobs;
    }

    [HttpGet]
    public IReadOnlyList<JobSnapshot> List() => _jobs.List();

    [HttpGet("{id:guid}")]
    public ActionResult<JobSnapshot> Get(Guid id) => _jobs.Find(id) is { } job ? job : NotFound();

    [HttpDelete("{id:guid}")]
    public ActionResult<JobSnapshot> Cancel(Guid id) => _jobs.Cancel(id) is { } job ? job : NotFound();
}

[ApiController]
[Route("api/v1/reports")]
public sealed class ReportsController : ControllerBase
{
    public const int MaxListSize = 200;

    private readonly IReportStore _store;

    public ReportsController(IReportStore store)
    {
        _store = store;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] ReportKind? kind, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StoredReport> reports = await _store.ListAsync(kind, Math.Clamp(limit, 1, MaxListSize), cancellationToken).ConfigureAwait(false);
        return Ok(reports.Select(r => new { r.Id, r.Kind, r.CreatedAt, r.Title }));
    }

    /// <summary>Returns the stored report document as-is.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        StoredReport? report = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (report is null)
        {
            return NotFound();
        }

        return Content(
            $$"""{"id":"{{report.Id}}","kind":"{{report.Kind}}","createdAt":"{{report.CreatedAt:O}}","report":{{report.PayloadJson}}}""",
            "application/json");
    }
}

[ApiController]
[Route("api/v1/database")]
public sealed class DatabaseController : ControllerBase
{
    /// <summary>Connectivity, server version and HypoPG availability of the target and shadow databases.</summary>
    [HttpGet("status")]
    public async Task<IReadOnlyList<DatabaseStatus>> Status([FromServices] IDatabaseStatusProbe probe, CancellationToken cancellationToken)
        => await probe.ProbeAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Whether the target database holds the demo dataset.</summary>
    [HttpGet("seed")]
    public async Task<object> SeedStatus([FromServices] IDemoDataSeeder seeder, CancellationToken cancellationToken)
        => new { seeded = await seeder.IsSeededAsync(cancellationToken).ConfigureAwait(false), tables = DemoDataGenerator.Tables };

    /// <summary>Loads the demo dataset (binary COPY, Zipf/Pareto skew) as a background job; progress on <c>seed.progress</c>.</summary>
    [HttpPost("seed")]
    [EnableRateLimiting(RateLimitingSetup.HeavyPolicy)]
    public ActionResult<JobSnapshot> Seed([FromServices] JobManager jobs, SeedRequest? request)
    {
        SeedRequest body = request ?? new SeedRequest();
        JobSnapshot job = DemoDataSeeding.Enqueue(jobs, new DemoSeedRequest(body.Scale, body.Replace, body.IncludeShadow), User.Identity?.Name ?? "anonymous");
        return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { id = job.Id }, job);
    }
}

internal static class JobSupport
{
    /// <summary>Runs the live advisor (without HypoPG verification) to pick the index set for a job.</summary>
    public static async Task<IndexAdvisorReport> AdvisorAsync(
        IServiceProvider services,
        IReadOnlyList<LiveWorkloadQuery> queries,
        long budget,
        double writePenaltyWeight,
        IProgress<OperationProgress> progress,
        CancellationToken cancellationToken)
    {
        LiveAdvisorResult result = await services.GetRequiredService<LiveWorkloadAdvisor>()
            .RecommendAsync(new LiveAdvisorRequest(queries, budget, VerifyWithHypoPg: false, writePenaltyWeight), new ProgressRange(progress, 0, 20), cancellationToken)
            .ConfigureAwait(false);
        if (result.Report.Recommendations.Count == 0)
        {
            throw new DomainException("The advisor found no index worth building for this workload and budget.");
        }

        return result.Report;
    }
}
