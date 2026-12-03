using QueryMind.Domain.Common;

namespace QueryMind.Domain.Costing;

/// <summary>PostgreSQL planner cost constants (GUCs), defaults as shipped with PostgreSQL 16.</summary>
public sealed record PlannerCostParameters
{
    public static PlannerCostParameters Default { get; } = new();

    public double SeqPageCost { get; init; } = 1.0;

    public double RandomPageCost { get; init; } = 4.0;

    public double CpuTupleCost { get; init; } = 0.01;

    public double CpuIndexTupleCost { get; init; } = 0.005;

    public double CpuOperatorCost { get; init; } = 0.0025;

    /// <summary><c>effective_cache_size</c> in 8 kB pages (default 4 GB).</summary>
    public double EffectiveCacheSizePages { get; init; } = 524288;

    public void Validate()
    {
        if (SeqPageCost <= 0 || RandomPageCost <= 0 || CpuTupleCost <= 0 || CpuIndexTupleCost <= 0
            || CpuOperatorCost <= 0 || EffectiveCacheSizePages < 1)
        {
            throw new DomainException("Planner cost parameters must be positive.");
        }
    }
}
