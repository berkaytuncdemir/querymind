using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using QueryMind.Api.Jobs;

namespace QueryMind.Api.Hubs;

/// <summary>
/// Live job progress. Clients call <see cref="Subscribe"/> with a job id and then receive
/// <c>simulation.progress</c> / <c>benchmark.progress</c>, <c>job.completed</c> and <c>job.failed</c> events carrying a
/// <see cref="JobSnapshot"/>.
/// </summary>
[Authorize]
public sealed class ProgressHub : Hub
{
    public const string Path = "/hubs/progress";

    private readonly JobManager _jobs;

    public ProgressHub(JobManager jobs)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
    }

    public static string GroupName(Guid jobId) => "job:" + jobId.ToString("N");

    /// <summary>Joins the job's group and returns its current state (so late subscribers do not miss a finished job).</summary>
    public async Task<JobSnapshot?> Subscribe(Guid jobId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(jobId)).ConfigureAwait(false);
        return _jobs.Find(jobId);
    }

    public Task Unsubscribe(Guid jobId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(jobId));
}
