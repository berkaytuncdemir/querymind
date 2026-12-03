using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using QueryMind.Application.Abstractions;

namespace QueryMind.Api.Jobs;

/// <summary>Thread-safe registry and FIFO queue of background jobs. Jobs are executed one at a time by <see cref="JobWorker"/>.</summary>
public sealed class JobManager
{
    private readonly ConcurrentDictionary<Guid, JobEntry> _jobs = new();
    private readonly Channel<JobEntry> _queue;
    private readonly Channel<JobSnapshot> _events = Channel.CreateUnbounded<JobSnapshot>(new UnboundedChannelOptions { SingleReader = true });
    private readonly JobOptions _options;
    private readonly TimeProvider _time;

    public JobManager(IOptions<JobOptions> options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _queue = Channel.CreateBounded<JobEntry>(new BoundedChannelOptions(_options.QueueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
    }

    internal ChannelReader<JobEntry> Queue => _queue.Reader;

    /// <summary>Snapshots in the order they changed; consumed by the SignalR notifier.</summary>
    internal ChannelReader<JobSnapshot> Events => _events.Reader;

    public JobSnapshot Enqueue(JobKind kind, string requestedBy, JobWork work)
    {
        ArgumentNullException.ThrowIfNull(work);
        PruneFinished();
        var entry = new JobEntry(Guid.NewGuid(), kind, requestedBy, _time.GetUtcNow(), work);
        _jobs[entry.Id] = entry;
        if (!_queue.Writer.TryWrite(entry))
        {
            _jobs.TryRemove(entry.Id, out _);
            entry.Dispose();
            throw new JobQueueFullException();
        }

        return Publish(entry.Snapshot());
    }

    public JobSnapshot? Find(Guid id) => _jobs.TryGetValue(id, out JobEntry? entry) ? entry.Snapshot() : null;

    public IReadOnlyList<JobSnapshot> List() => _jobs.Values.Select(e => e.Snapshot()).OrderByDescending(s => s.CreatedAt).ToList();

    /// <summary>Requests cancellation; queued jobs are cancelled immediately, running jobs cooperatively.</summary>
    public JobSnapshot? Cancel(Guid id)
    {
        if (!_jobs.TryGetValue(id, out JobEntry? entry))
        {
            return null;
        }

        JobSnapshot? changed = entry.RequestCancellation(_time.GetUtcNow());
        return changed is null ? entry.Snapshot() : Publish(changed);
    }

    internal JobSnapshot? Start(JobEntry entry) => entry.TryStart(_time.GetUtcNow()) is { } snapshot ? Publish(snapshot) : null;

    internal void ReportProgress(JobEntry entry, OperationProgress progress)
    {
        if (entry.UpdateProgress(progress) is { } snapshot)
        {
            Publish(snapshot);
        }
    }

    internal JobSnapshot Complete(JobEntry entry, JobState state, string? error, Guid? reportId)
        => Publish(entry.Complete(state, error, reportId, _time.GetUtcNow()));

    private JobSnapshot Publish(JobSnapshot snapshot)
    {
        _events.Writer.TryWrite(snapshot);
        return snapshot;
    }

    private void PruneFinished()
    {
        List<JobEntry> finished = _jobs.Values.Where(e => e.Snapshot().IsFinished).ToList();
        int excess = finished.Count - _options.RetainedFinishedJobs + 1;
        foreach (JobEntry entry in finished.OrderBy(e => e.Snapshot().CompletedAt).Take(Math.Max(0, excess)))
        {
            if (_jobs.TryRemove(entry.Id, out JobEntry? removed))
            {
                removed.Dispose();
            }
        }
    }
}

/// <summary>Mutable state of one job; every mutation happens under a lock and yields a new snapshot.</summary>
internal sealed class JobEntry : IDisposable
{
    /// <summary>Progress events closer than this (in percent) within the same stage are coalesced.</summary>
    private const double MinimumProgressStep = 0.5;

    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancellation = new();
    private JobSnapshot _snapshot;

    public JobEntry(Guid id, JobKind kind, string requestedBy, DateTimeOffset createdAt, JobWork work)
    {
        Id = id;
        Work = work;
        _snapshot = new JobSnapshot(id, kind, JobState.Queued, 0, "queued", "Waiting for the worker", requestedBy, createdAt, null, null, null, null);
    }

    public Guid Id { get; }

    public JobWork Work { get; }

    public CancellationToken CancellationToken => _cancellation.Token;

    public JobSnapshot Snapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    public JobSnapshot? TryStart(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_snapshot.State != JobState.Queued)
            {
                return null;
            }

            _snapshot = _snapshot with { State = JobState.Running, StartedAt = now, Stage = "starting", Message = "Job started" };
            return _snapshot;
        }
    }

    public JobSnapshot? UpdateProgress(OperationProgress progress)
    {
        lock (_gate)
        {
            if (_snapshot.State != JobState.Running)
            {
                return null;
            }

            // Progress never goes backwards and tiny steps are coalesced to keep the SignalR stream light.
            double percent = Math.Max(_snapshot.Percent, Math.Min(progress.Percent, 99.9));
            bool sameStage = string.Equals(progress.Stage, _snapshot.Stage, StringComparison.Ordinal);
            if (sameStage && percent - _snapshot.Percent < MinimumProgressStep)
            {
                return null;
            }

            _snapshot = _snapshot with { Percent = percent, Stage = progress.Stage, Message = progress.Message };
            return _snapshot;
        }
    }

    public JobSnapshot Complete(JobState state, string? error, Guid? reportId, DateTimeOffset now)
    {
        lock (_gate)
        {
            _snapshot = _snapshot with
            {
                State = state,
                Percent = state == JobState.Succeeded ? 100 : _snapshot.Percent,
                Stage = state.ToString().ToLowerInvariant(),
                Message = state switch
                {
                    JobState.Succeeded => "Completed",
                    JobState.Cancelled => "Cancelled",
                    _ => "Failed",
                },
                Error = error,
                ReportId = reportId,
                CompletedAt = now,
            };
            return _snapshot;
        }
    }

    public JobSnapshot? RequestCancellation(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_snapshot.IsFinished)
            {
                return null;
            }

            _cancellation.Cancel();
            if (_snapshot.State == JobState.Queued)
            {
                _snapshot = _snapshot with { State = JobState.Cancelled, Stage = "cancelled", Message = "Cancelled before start", CompletedAt = now };
                return _snapshot;
            }

            _snapshot = _snapshot with { Message = "Cancellation requested" };
            return _snapshot;
        }
    }

    public void Dispose() => _cancellation.Dispose();
}
