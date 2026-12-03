using QueryMind.Application.Abstractions;

namespace QueryMind.Application.Seeding;

/// <param name="Scale">Dataset scale; 1 = ~4M rows (1M orders).</param>
/// <param name="Replace">Drop and recreate the demo tables when they already exist.</param>
/// <param name="IncludeShadow">Load the identical dataset into the shadow database too.</param>
public sealed record DemoSeedRequest(double Scale = 1, bool Replace = false, bool IncludeShadow = true);

public sealed record SeededTable(string Table, long Rows);

public sealed record SeededDatabase(string Role, string Database, IReadOnlyList<SeededTable> Tables, double CopyMs, double TotalMs)
{
    public long TotalRows => Tables.Sum(t => t.Rows);
}

public sealed record DemoSeedReport(double Scale, int RandomSeed, IReadOnlyList<SeededDatabase> Databases, double DurationMs)
{
    public long TotalRows => Databases.Sum(d => d.TotalRows);

    /// <summary>Rows written by binary COPY per second of wall-clock time, over all databases.</summary>
    public double RowsPerSecond => DurationMs > 0 ? TotalRows / (DurationMs / 1000) : 0;
}

/// <summary>Loads the demo dataset with PostgreSQL binary COPY.</summary>
public interface IDemoDataSeeder
{
    /// <summary>True when the target database already holds the demo tables with data.</summary>
    Task<bool> IsSeededAsync(CancellationToken cancellationToken);

    Task<DemoSeedReport> SeedAsync(DemoSeedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken);
}
