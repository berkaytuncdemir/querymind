using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using QueryMind.Api.Hosting;
using QueryMind.Api.Hubs;
using QueryMind.Application.Abstractions;

namespace QueryMind.Api.Jobs;

/// <summary>
/// Runs queued jobs sequentially (benchmarks must not overlap), persists their reports to the history store and
/// streams every state change to the SignalR group of the job.
/// </summary>
public sealed partial class JobWorker : BackgroundService
{
    private readonly JobManager _jobs;
    private readonly IServiceScopeFactory _scopes;
    private readonly IHubContext<ProgressHub> _hub;
    private readonly ILogger<JobWorker> _logger;

    public JobWorker(JobManager jobs, IServiceScopeFactory scopes, IHubContext<ProgressHub> hub, ILogger<JobWorker> logger)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Name of the progress event for a job kind: <c>simulation.progress</c>, <c>benchmark.progress</c> or <c>seed.progress</c>.</summary>
    public static string ProgressEvent(JobKind kind) => kind switch
    {
        JobKind.ShadowBenchmark => "benchmark.progress",
        JobKind.DataSeed => "seed.progress",
        _ => "simulation.progress",
    };

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.WhenAll(ProcessJobsAsync(stoppingToken), PumpEventsAsync(stoppingToken));

    private async Task ProcessJobsAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (JobEntry entry in _jobs.Queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await RunAsync(entry, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            LogStopping(_logger);
        }
    }

    private async Task RunAsync(JobEntry entry, CancellationToken stoppingToken)
    {
        if (_jobs.Start(entry) is null)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(entry.CancellationToken, stoppingToken);
        var progress = new JobProgress(_jobs, entry);
        try
        {
            await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
            JobResult result = await entry.Work(scope.ServiceProvider, progress, linked.Token).ConfigureAwait(false);
            IReportStore store = scope.ServiceProvider.GetRequiredService<IReportStore>();
            string payload = JsonSerializer.Serialize(result.Payload, result.Payload.GetType(), ApiJson.Options);
            await store.SaveAsync(new StoredReport(entry.Id, result.ReportKind, DateTimeOffset.UtcNow, result.Title, payload), CancellationToken.None).ConfigureAwait(false);
            _jobs.Complete(entry, JobState.Succeeded, null, entry.Id);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            _jobs.Complete(entry, JobState.Cancelled, "The job was cancelled.", null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogJobFailed(_logger, entry.Id, ex);
            _jobs.Complete(entry, JobState.Failed, ApiErrors.Describe(ex), null);
        }
    }

    private async Task PumpEventsAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (JobSnapshot snapshot in _jobs.Events.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                string name = snapshot.State switch
                {
                    JobState.Succeeded => "job.completed",
                    JobState.Failed or JobState.Cancelled => "job.failed",
                    _ => ProgressEvent(snapshot.Kind),
                };
                try
                {
                    await _hub.Clients.Group(ProgressHub.GroupName(snapshot.Id)).SendAsync(name, snapshot, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    LogNotifyFailed(_logger, snapshot.Id, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            LogStopping(_logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId} failed")]
    private static partial void LogJobFailed(ILogger logger, Guid jobId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not push progress of job {JobId} to SignalR clients")]
    private static partial void LogNotifyFailed(ILogger logger, Guid jobId, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job worker stopping")]
    private static partial void LogStopping(ILogger logger);

    private sealed class JobProgress : IProgress<OperationProgress>
    {
        private readonly JobManager _jobs;
        private readonly JobEntry _entry;

        public JobProgress(JobManager jobs, JobEntry entry)
        {
            _jobs = jobs;
            _entry = entry;
        }

        public void Report(OperationProgress value) => _jobs.ReportProgress(_entry, value);
    }
}
