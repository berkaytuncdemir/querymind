using QueryMind.Domain.Common;

namespace QueryMind.Domain.Costing;

/// <summary>
/// Tunables of the index maintenance (write amplification) model. The defaults mirror PostgreSQL
/// behaviour: autovacuum thresholds, B-tree page split cost and the share of UPDATEs that stay HOT
/// when no indexed column changes.
/// </summary>
public sealed record WriteCostParameters
{
    public static WriteCostParameters Default { get; } = new();

    /// <summary>Probability that inserting into a random leaf position forces a later dirty page write-back.</summary>
    public double RandomLeafWriteFraction { get; init; } = 0.5;

    /// <summary>Pages written by one B-tree page split (left, right, parent).</summary>
    public double PagesWrittenPerSplit { get; init; } = 3;

    /// <summary>Fixed WAL record overhead per index tuple, in bytes.</summary>
    public double WalRecordOverheadBytes { get; init; } = 50;

    /// <summary>Share of UPDATEs that remain heap-only (HOT) when no indexed column is modified.</summary>
    public double HotUpdateSuccessRate { get; init; } = 0.9;

    /// <summary><c>autovacuum_vacuum_scale_factor</c>.</summary>
    public double AutovacuumScaleFactor { get; init; } = 0.2;

    /// <summary><c>autovacuum_vacuum_threshold</c>.</summary>
    public double AutovacuumThreshold { get; init; } = 50;

    /// <summary>Global multiplier to make the optimiser more (&gt;1) or less (&lt;1) write-averse.</summary>
    public double WriteAmplificationMultiplier { get; init; } = 1.0;

    public void Validate()
    {
        if (RandomLeafWriteFraction is < 0 or > 1 || HotUpdateSuccessRate is < 0 or > 1)
        {
            throw new DomainException("Fractions in write cost parameters must be in [0, 1].");
        }

        if (PagesWrittenPerSplit < 0 || WalRecordOverheadBytes < 0 || AutovacuumScaleFactor <= 0
            || AutovacuumThreshold < 0 || WriteAmplificationMultiplier < 0)
        {
            throw new DomainException("Write cost parameters must be non-negative.");
        }
    }
}
