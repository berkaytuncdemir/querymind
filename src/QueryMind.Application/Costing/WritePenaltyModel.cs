using QueryMind.Domain.Costing;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Costing;

/// <summary>Per-tuple maintenance cost of one index, in planner cost units.</summary>
/// <param name="InsertCostPerTuple">Cost of adding one index entry (descent, leaf write-back, splits, WAL).</param>
/// <param name="CleanupCostPerDeadTuple">Amortised VACUUM cost of removing one dead index entry.</param>
public sealed record IndexMaintenanceCost(double InsertCostPerTuple, double CleanupCostPerDeadTuple);

/// <summary>An index as seen by the write model: its maintenance cost and the columns it stores.</summary>
public sealed record MaintainedIndex(IndexMaintenanceCost Cost, IReadOnlyCollection<string> Columns);

/// <summary>
/// Write amplification model. Every INSERT adds an entry to every index; DELETE leaves dead entries that
/// VACUUM must later remove; an UPDATE is HOT (no index work at all) unless it modifies an indexed column
/// or the page is full — and a single index on an updated column turns every UPDATE into a non-HOT update
/// that must insert into <em>all</em> indexes of the table. This is why the penalty of a configuration is
/// not the sum of per-index penalties.
/// </summary>
public sealed class WritePenaltyModel
{
    private readonly PlannerCostParameters _planner;
    private readonly WriteCostParameters _write;

    public WritePenaltyModel(PlannerCostParameters planner, WriteCostParameters write)
    {
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentNullException.ThrowIfNull(write);
        planner.Validate();
        write.Validate();
        _planner = planner;
        _write = write;
    }

    public WriteCostParameters Parameters => _write;

    public IndexMaintenanceCost MaintenanceCost(IndexCandidate candidate, TableStatistics table)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return MaintenanceCost(candidate.AllColumns.ToList(), candidate.KeyColumns[0].Column, table);
    }

    public IndexMaintenanceCost MaintenanceCost(ExistingIndex index, TableStatistics table)
    {
        ArgumentNullException.ThrowIfNull(index);
        return MaintenanceCost(index.AllColumns.ToList(), index.KeyColumns[0], table);
    }

    public IndexMaintenanceCost MaintenanceCost(IReadOnlyList<string> columns, string leadingColumn, TableStatistics table)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(table);
        IndexSizeEstimate size = IndexSizeEstimator.Estimate(columns, table);
        double rows = Math.Max(2, table.RowCount);
        double correlation = table.FindColumn(leadingColumn)?.Correlation ?? 0;
        double c2 = correlation * correlation;
        double tuplesPerLeaf = size.TuplesPerLeafPage;

        double cpu = _planner.CpuIndexTupleCost + (Math.Ceiling(Math.Log2(rows)) * _planner.CpuOperatorCost);

        // Monotonic keys (c² → 1) append to the rightmost leaf, so one page write is shared by a full page of
        // entries; random keys dirty a different leaf almost every time.
        double leafWrite = _planner.RandomPageCost * ((c2 / tuplesPerLeaf) + ((1 - c2) * _write.RandomLeafWriteFraction));

        // Random inserts split pages about twice as often (pages are left half full after a split).
        double splitRate = (c2 / tuplesPerLeaf) + ((1 - c2) * 2 / tuplesPerLeaf);
        double split = splitRate * _write.PagesWrittenPerSplit * _planner.RandomPageCost;

        double wal = (size.TupleSizeBytes + _write.WalRecordOverheadBytes) / IndexSizeEstimator.BlockSize * _planner.SeqPageCost;

        double insert = (cpu + leafWrite + split + wal) * _write.WriteAmplificationMultiplier;

        // VACUUM scans the whole index once per autovacuum cycle; amortise over the dead tuples of a cycle.
        double deadPerCycle = (_write.AutovacuumScaleFactor * table.RowCount) + _write.AutovacuumThreshold;
        double cleanup = ((size.TotalPages * _planner.SeqPageCost / Math.Max(1, deadPerCycle)) + _planner.CpuIndexTupleCost)
            * _write.WriteAmplificationMultiplier;

        return new IndexMaintenanceCost(insert, cleanup);
    }

    /// <summary>Index maintenance cost of one execution of a write statement given the indexes on its table.</summary>
    public double StatementCost(StatementKind kind, double rows, IReadOnlyList<string>? updatedColumns, IReadOnlyCollection<MaintainedIndex> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        if (indexes.Count == 0 || rows <= 0)
        {
            return 0;
        }

        switch (kind)
        {
            case StatementKind.Insert:
                return rows * indexes.Sum(i => i.Cost.InsertCostPerTuple);
            case StatementKind.Delete:
                return rows * indexes.Sum(i => i.Cost.CleanupCostPerDeadTuple);
            case StatementKind.Update:
                bool touchesIndexedColumn = updatedColumns is null || updatedColumns.Count == 0
                    || indexes.Any(i => updatedColumns.Any(c => i.Columns.Contains(c)));
                double nonHotProbability = touchesIndexedColumn ? 1 : 1 - _write.HotUpdateSuccessRate;
                return rows * nonHotProbability * indexes.Sum(i => i.Cost.InsertCostPerTuple + i.Cost.CleanupCostPerDeadTuple);
            default:
                return 0;
        }
    }
}
