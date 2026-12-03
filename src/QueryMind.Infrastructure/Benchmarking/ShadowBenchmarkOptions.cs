namespace QueryMind.Infrastructure.Benchmarking;

public sealed class ShadowBenchmarkOptions
{
    public const string SectionName = "QueryMind:Benchmark";

    /// <summary>Upper bound for one measured statement execution on the shadow database.</summary>
    public int StatementTimeoutSeconds { get; set; } = 300;

    /// <summary>Upper bound for building one index on the shadow database.</summary>
    public int IndexBuildTimeoutSeconds { get; set; } = 3600;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (StatementTimeoutSeconds <= 0)
        {
            errors.Add("StatementTimeoutSeconds must be positive.");
        }

        if (IndexBuildTimeoutSeconds <= 0)
        {
            errors.Add("IndexBuildTimeoutSeconds must be positive.");
        }

        return errors;
    }
}
