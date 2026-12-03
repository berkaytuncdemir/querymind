using QueryMind.Domain.Common;

namespace QueryMind.Application.Indexing;

/// <summary>Knobs controlling the size of the candidate space.</summary>
public sealed record CandidateGenerationOptions
{
    public static CandidateGenerationOptions Default { get; } = new();

    /// <summary>Maximum number of key columns in a composite candidate.</summary>
    public int MaxKeyColumns { get; init; } = 3;

    /// <summary>Generate covering (INCLUDE) variants when EXPLAIN VERBOSE output columns are known.</summary>
    public bool GenerateCoveringIndexes { get; init; } = true;

    /// <summary>Upper bound for INCLUDE columns of a covering candidate.</summary>
    public int MaxIncludeColumns { get; init; } = 4;

    /// <summary>Tables smaller than this many heap pages are skipped: a sequential scan is already cheap.</summary>
    public long MinTablePages { get; init; } = 8;

    public void Validate()
    {
        if (MaxKeyColumns is < 1 or > 32 || MaxIncludeColumns < 0 || MinTablePages < 0)
        {
            throw new DomainException("Invalid candidate generation options.");
        }
    }
}
