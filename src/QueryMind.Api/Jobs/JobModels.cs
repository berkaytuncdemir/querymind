using QueryMind.Application.Abstractions;

namespace QueryMind.Api.Jobs;

public enum JobKind
{
    WhatIfSimulation,
    ShadowBenchmark,
    DataSeed,
}

public enum JobState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>Immutable view of a background job, sent over REST and SignalR.</summary>
public sealed record JobSnapshot(
    Guid Id,
    JobKind Kind,
    JobState State,
    double Percent,
    string Stage,
    string Message,
    string RequestedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Error,
    Guid? ReportId)
{
    public bool IsFinished => State is JobState.Succeeded or JobState.Failed or JobState.Cancelled;
}

/// <summary>The outcome of a job: the object stored in the report history.</summary>
public sealed record JobResult(ReportKind ReportKind, string Title, object Payload);

/// <summary>The work a job performs, resolved from a fresh DI scope.</summary>
public delegate Task<JobResult> JobWork(IServiceProvider services, IProgress<OperationProgress> progress, CancellationToken cancellationToken);

/// <summary>Raised when the job queue is full.</summary>
public sealed class JobQueueFullException : Exception
{
    public JobQueueFullException()
        : base("Too many jobs are queued; try again later.")
    {
    }

    public JobQueueFullException(string message)
        : base(message)
    {
    }

    public JobQueueFullException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class JobOptions
{
    public const string SectionName = "QueryMind:Jobs";

    /// <summary>Maximum number of queued (not yet running) jobs.</summary>
    public int QueueCapacity { get; set; } = 16;

    /// <summary>Finished jobs kept in memory for status queries (reports themselves are persisted).</summary>
    public int RetainedFinishedJobs { get; set; } = 200;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (QueueCapacity < 1)
        {
            errors.Add("Jobs:QueueCapacity must be at least 1.");
        }

        if (RetainedFinishedJobs < 1)
        {
            errors.Add("Jobs:RetainedFinishedJobs must be at least 1.");
        }

        return errors;
    }
}
