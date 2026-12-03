using QueryMind.Application.Abstractions;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;

namespace QueryMind.Application.Benchmarking;

public sealed record ShadowBenchmarkRequest
{
    public const int MaxIterations = 50;

    public ShadowBenchmarkRequest(
        IReadOnlyList<SimulationQuery> queries,
        IReadOnlyList<IndexCandidate> indexes,
        int iterations = 5,
        int warmupIterations = 1)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(indexes);
        if (queries.Count == 0)
        {
            throw new DomainException("A benchmark needs at least one query.");
        }

        if (indexes.Count == 0)
        {
            throw new DomainException("A benchmark needs at least one index to build.");
        }

        if (queries.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != queries.Count)
        {
            throw new DomainException("Query ids must be unique.");
        }

        if (iterations is < 1 or > MaxIterations)
        {
            throw new DomainException($"Iterations must be between 1 and {MaxIterations}.");
        }

        if (warmupIterations is < 0 or > MaxIterations)
        {
            throw new DomainException($"Warm-up iterations must be between 0 and {MaxIterations}.");
        }

        Queries = queries;
        Indexes = indexes.Distinct().ToList();
        Iterations = iterations;
        WarmupIterations = warmupIterations;
    }

    public IReadOnlyList<SimulationQuery> Queries { get; }

    public IReadOnlyList<IndexCandidate> Indexes { get; }

    public int Iterations { get; }

    public int WarmupIterations { get; }
}

/// <summary>Aggregated <c>EXPLAIN (ANALYZE, BUFFERS)</c> measurements of one statement in one configuration.</summary>
public sealed record ExecutionMeasurement(
    double MedianExecutionMs,
    double MinExecutionMs,
    double MaxExecutionMs,
    double MedianPlanningMs,
    long SharedHitBlocks,
    long SharedReadBlocks,
    double PlannerTotalCost,
    IReadOnlyList<string> IndexesUsed,
    string PlanJson)
{
    public long SharedBlocksTouched => SharedHitBlocks + SharedReadBlocks;

    public double SharedHitRatio => SharedBlocksTouched == 0 ? 1 : (double)SharedHitBlocks / SharedBlocksTouched;
}

public sealed record QueryBenchmarkResult(string QueryId, double Frequency, bool IsWrite, ExecutionMeasurement Before, ExecutionMeasurement After)
{
    public double ImprovementPercent => Before.MedianExecutionMs > 0
        ? (Before.MedianExecutionMs - After.MedianExecutionMs) / Before.MedianExecutionMs * 100
        : 0;

    public double Speedup => After.MedianExecutionMs > 0 ? Before.MedianExecutionMs / After.MedianExecutionMs : double.PositiveInfinity;

    public long BlocksSaved => Before.SharedBlocksTouched - After.SharedBlocksTouched;
}

/// <summary>An index physically built on the shadow database.</summary>
public sealed record BuiltIndexResult(IndexCandidate Candidate, string IndexName, long SizeBytes, double BuildTimeMs, bool PreExisting, bool Dropped);

public sealed record ShadowBenchmarkReport(
    string ShadowDatabase,
    int Iterations,
    int WarmupIterations,
    IReadOnlyList<QueryBenchmarkResult> Queries,
    IReadOnlyList<BuiltIndexResult> Indexes,
    TimeSpan Duration)
{
    public double WeightedBeforeMs => Queries.Sum(q => q.Frequency * q.Before.MedianExecutionMs);

    public double WeightedAfterMs => Queries.Sum(q => q.Frequency * q.After.MedianExecutionMs);

    public double ImprovementPercent => WeightedBeforeMs > 0 ? (WeightedBeforeMs - WeightedAfterMs) / WeightedBeforeMs * 100 : 0;

    public long TotalIndexSizeBytes => Indexes.Sum(i => i.SizeBytes);

    public bool AllCreatedIndexesDropped => Indexes.Where(i => !i.PreExisting).All(i => i.Dropped);
}

/// <summary>
/// Validates a recommendation on the isolated shadow database: measures the workload, physically builds the
/// indexes, measures again and always drops the indexes it created.
/// </summary>
public interface IShadowBenchmarkRunner
{
    Task<ShadowBenchmarkReport> RunAsync(
        ShadowBenchmarkRequest request,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}
