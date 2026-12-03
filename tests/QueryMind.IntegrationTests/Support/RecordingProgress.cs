using System.Collections.Concurrent;
using QueryMind.Application.Abstractions;

namespace QueryMind.IntegrationTests.Support;

/// <summary>Synchronous <see cref="IProgress{T}"/> that records every report in order.</summary>
public sealed class RecordingProgress : IProgress<OperationProgress>
{
    private readonly ConcurrentQueue<OperationProgress> _reports = new();

    public IReadOnlyList<OperationProgress> Reports => _reports.ToList();

    public void Report(OperationProgress value) => _reports.Enqueue(value);
}
