namespace QueryMind.Infrastructure;

/// <summary>
/// Connection settings consumed by the Phase 2 adapters (HypoPG what-if estimator, shadow benchmark runner,
/// SQLite history store).
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "QueryMind:Database";

    /// <summary>PostgreSQL database whose workload is analysed (read-only usage + HypoPG).</summary>
    public string? TargetConnectionString { get; set; }

    /// <summary>Isolated PostgreSQL database where recommended indexes are physically built and benchmarked.</summary>
    public string? ShadowConnectionString { get; set; }

    /// <summary>SQLite file storing analysis history and benchmark reports.</summary>
    public string HistoryDatabasePath { get; set; } = "querymind-history.db";

    /// <summary>Returns the list of configuration problems; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(HistoryDatabasePath))
        {
            errors.Add("HistoryDatabasePath must not be empty.");
        }

        if (!string.IsNullOrWhiteSpace(TargetConnectionString)
            && string.Equals(TargetConnectionString, ShadowConnectionString, StringComparison.Ordinal))
        {
            errors.Add("The shadow database must differ from the target database: benchmarks create real indexes.");
        }

        return errors;
    }
}
