namespace QueryMind.Application.Abstractions;

/// <summary>Kinds of persisted reports.</summary>
public enum ReportKind
{
    WhatIfSimulation,
    ShadowBenchmark,
    LiveAdvisor,
    DataSeed,
}

/// <summary>A persisted report: metadata plus the serialized JSON payload.</summary>
public sealed record StoredReport(Guid Id, ReportKind Kind, DateTimeOffset CreatedAt, string Title, string PayloadJson);

/// <summary>Durable history of analysis and benchmark reports.</summary>
public interface IReportStore
{
    Task SaveAsync(StoredReport report, CancellationToken cancellationToken);

    Task<StoredReport?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Most recent reports first, optionally filtered by kind.</summary>
    Task<IReadOnlyList<StoredReport>> ListAsync(ReportKind? kind, int limit, CancellationToken cancellationToken);
}
