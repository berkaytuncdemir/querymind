namespace QueryMind.Domain.Plans;

/// <summary>Planner estimates of a node; costs are in PostgreSQL abstract cost units, rows are per loop.</summary>
public sealed record PlanEstimate(double StartupCost, double TotalCost, double Rows, int Width);

/// <summary>Measured execution of a node (EXPLAIN ANALYZE). Times and rows are averages per loop.</summary>
public sealed record ActualExecution(double StartupTimeMs, double TotalTimeMs, double Rows, double Loops)
{
    public bool WasExecuted => Loops > 0;

    public double TotalRows => Rows * Loops;
}

/// <summary>EXPLAIN (BUFFERS) block counters. Values reported by PostgreSQL are inclusive of child nodes.</summary>
public sealed record BufferUsage
{
    public static BufferUsage Empty { get; } = new();

    public long SharedHit { get; init; }

    public long SharedRead { get; init; }

    public long SharedDirtied { get; init; }

    public long SharedWritten { get; init; }

    public long LocalHit { get; init; }

    public long LocalRead { get; init; }

    public long LocalDirtied { get; init; }

    public long LocalWritten { get; init; }

    public long TempRead { get; init; }

    public long TempWritten { get; init; }

    public double IoReadTimeMs { get; init; }

    public double IoWriteTimeMs { get; init; }

    public long SharedAccessed => SharedHit + SharedRead;

    /// <summary>Shared buffer cache hit ratio in [0,1], or null when no shared block was touched.</summary>
    public double? SharedHitRatio => SharedAccessed == 0 ? null : (double)SharedHit / SharedAccessed;

    public BufferUsage Add(BufferUsage other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new BufferUsage
        {
            SharedHit = SharedHit + other.SharedHit,
            SharedRead = SharedRead + other.SharedRead,
            SharedDirtied = SharedDirtied + other.SharedDirtied,
            SharedWritten = SharedWritten + other.SharedWritten,
            LocalHit = LocalHit + other.LocalHit,
            LocalRead = LocalRead + other.LocalRead,
            LocalDirtied = LocalDirtied + other.LocalDirtied,
            LocalWritten = LocalWritten + other.LocalWritten,
            TempRead = TempRead + other.TempRead,
            TempWritten = TempWritten + other.TempWritten,
            IoReadTimeMs = IoReadTimeMs + other.IoReadTimeMs,
            IoWriteTimeMs = IoWriteTimeMs + other.IoWriteTimeMs,
        };
    }

    /// <summary>Component-wise difference clamped at zero (used to derive exclusive buffers of a node).</summary>
    public BufferUsage SubtractClamped(BufferUsage other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new BufferUsage
        {
            SharedHit = Math.Max(0, SharedHit - other.SharedHit),
            SharedRead = Math.Max(0, SharedRead - other.SharedRead),
            SharedDirtied = Math.Max(0, SharedDirtied - other.SharedDirtied),
            SharedWritten = Math.Max(0, SharedWritten - other.SharedWritten),
            LocalHit = Math.Max(0, LocalHit - other.LocalHit),
            LocalRead = Math.Max(0, LocalRead - other.LocalRead),
            LocalDirtied = Math.Max(0, LocalDirtied - other.LocalDirtied),
            LocalWritten = Math.Max(0, LocalWritten - other.LocalWritten),
            TempRead = Math.Max(0, TempRead - other.TempRead),
            TempWritten = Math.Max(0, TempWritten - other.TempWritten),
            IoReadTimeMs = Math.Max(0, IoReadTimeMs - other.IoReadTimeMs),
            IoWriteTimeMs = Math.Max(0, IoWriteTimeMs - other.IoWriteTimeMs),
        };
    }
}

/// <summary>Sort node details.</summary>
public sealed record SortDetails(string? Method, long? SpaceUsedKb, string? SpaceType)
{
    public bool SpilledToDisk => string.Equals(SpaceType, "Disk", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Hash node details.</summary>
public sealed record HashDetails(long? Buckets, long? Batches, long? OriginalBatches, long? PeakMemoryKb)
{
    public bool SpilledToDisk => Batches > 1;
}

/// <summary>Trigger execution reported at the end of EXPLAIN ANALYZE.</summary>
public sealed record TriggerExecution(string Name, string? Relation, double TimeMs, double Calls);
