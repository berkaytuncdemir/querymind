using System.Globalization;
using QueryMind.Application.Parsing;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Plans;

public enum FindingSeverity
{
    Info,
    Warning,
    Critical,
}

public enum FindingCode
{
    SelectiveSequentialScan,
    RepeatedSequentialScan,
    RowEstimateMismatch,
    SortSpilledToDisk,
    HashSpilledToDisk,
    LossyBitmapHeapScan,
    TempFileIo,
    LowCacheHitRatio,
    DominantNode,
    NonSargablePredicate,
}

/// <summary>A deterministic diagnosis attached to a plan node.</summary>
public sealed record PlanFinding(string? QueryId, int NodeId, FindingCode Code, FindingSeverity Severity, string Message);

/// <summary>Rule-based detection of the classic performance anti-patterns visible in EXPLAIN ANALYZE output.</summary>
public sealed class PlanBottleneckDetector
{
    public const double SelectiveScanRemovedFraction = 0.9;
    public const double SelectiveScanMinRemovedRows = 10_000;
    public const double MisestimateThreshold = 10;
    public const double RepeatedScanLoops = 100;
    public const double DominantNodeShare = 0.5;

    public IReadOnlyList<PlanFinding> Analyze(QueryPlan plan, string? queryId = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var findings = new List<PlanFinding>();
        double? totalTime = plan.Root.InclusiveTimeMs;

        foreach (PlanNode node in plan.Nodes)
        {
            CheckSequentialScan(node, queryId, findings);
            CheckEstimate(node, queryId, findings);
            CheckSpills(node, queryId, findings);
            CheckPredicates(node, queryId, findings);

            if (totalTime is > 1 && node.ExclusiveTimeMs is double exclusive && exclusive / totalTime.Value >= DominantNodeShare)
            {
                findings.Add(new PlanFinding(queryId, node.Id, FindingCode.DominantNode, FindingSeverity.Info,
                    Format("{0} accounts for {1:0.#}% of execution time ({2:0.###} ms).", PlanGraph.BuildLabel(node), exclusive / totalTime.Value * 100, exclusive)));
            }
        }

        BufferUsage total = plan.Root.Buffers;
        if (total.SharedAccessed >= 1000 && total.SharedHitRatio is double ratio && ratio < 0.9)
        {
            findings.Add(new PlanFinding(queryId, plan.Root.Id, FindingCode.LowCacheHitRatio, ratio < 0.5 ? FindingSeverity.Warning : FindingSeverity.Info,
                Format("Shared buffer hit ratio is {0:0.#}% ({1} blocks read from disk/OS cache).", ratio * 100, total.SharedRead)));
        }

        return findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.NodeId)
            .ThenBy(f => f.Code)
            .ToList();
    }

    private static void CheckSequentialScan(PlanNode node, string? queryId, List<PlanFinding> findings)
    {
        if (node.Kind != PlanOperatorKind.SeqScan || node.Actual is not { WasExecuted: true } actual)
        {
            return;
        }

        double loops = actual.Loops;
        double removed = node.RowsRemovedByFilter * loops;
        double returned = actual.Rows * loops;
        double scanned = removed + returned;
        if (node.Filter is not null && scanned > 0)
        {
            double removedFraction = removed / scanned;
            if (removedFraction >= SelectiveScanRemovedFraction && removed >= SelectiveScanMinRemovedRows)
            {
                FindingSeverity severity = removedFraction >= 0.99 && removed >= 100_000 ? FindingSeverity.Critical : FindingSeverity.Warning;
                findings.Add(new PlanFinding(queryId, node.Id, FindingCode.SelectiveSequentialScan, severity,
                    Format("{0} reads {1:N0} rows but its filter discards {2:0.##}% of them: an index on the filtered columns is likely to help.", PlanGraph.BuildLabel(node), scanned, removedFraction * 100)));
            }
        }

        if (actual.Loops >= RepeatedScanLoops)
        {
            findings.Add(new PlanFinding(queryId, node.Id, FindingCode.RepeatedSequentialScan, FindingSeverity.Critical,
                Format("{0} is executed {1:N0} times (inner side of a nested loop): every outer row rescans the table.", PlanGraph.BuildLabel(node), actual.Loops)));
        }
    }

    private static void CheckEstimate(PlanNode node, string? queryId, List<PlanFinding> findings)
    {
        if (node.RowEstimateError is not double error || error < MisestimateThreshold || node.Actual is null)
        {
            return;
        }

        if (Math.Max(node.Estimate.Rows, node.Actual.Rows) < 100)
        {
            return;
        }

        string direction = node.Actual.Rows > node.Estimate.Rows ? "under" : "over";
        findings.Add(new PlanFinding(queryId, node.Id, FindingCode.RowEstimateMismatch, error >= 100 ? FindingSeverity.Critical : FindingSeverity.Warning,
            Format("{0}: planner {1}estimated rows by {2:0.#}x (estimated {3:N0}, actual {4:N0}). Consider ANALYZE or extended statistics.", PlanGraph.BuildLabel(node), direction, error, node.Estimate.Rows, node.Actual.Rows)));
    }

    private static void CheckSpills(PlanNode node, string? queryId, List<PlanFinding> findings)
    {
        if (node.Sort is { SpilledToDisk: true } sort)
        {
            findings.Add(new PlanFinding(queryId, node.Id, FindingCode.SortSpilledToDisk, FindingSeverity.Warning,
                Format("Sort spilled to disk ({0}, {1:N0} kB). Increase work_mem or avoid the sort with an ordered index.", sort.Method ?? "external sort", sort.SpaceUsedKb ?? 0)));
        }

        if (node.Hash is { SpilledToDisk: true } hash)
        {
            findings.Add(new PlanFinding(queryId, node.Id, FindingCode.HashSpilledToDisk, FindingSeverity.Warning,
                Format("Hash table needed {0} batches (originally {1}); the build side did not fit into work_mem.", hash.Batches ?? 0, hash.OriginalBatches ?? 0)));
        }

        if (node.LossyHeapBlocks is > 0)
        {
            findings.Add(new PlanFinding(queryId, node.Id, FindingCode.LossyBitmapHeapScan, FindingSeverity.Warning,
                Format("Bitmap became lossy on {0:N0} heap blocks, forcing rechecks ({1:N0} rows removed by recheck).", node.LossyHeapBlocks.Value, node.RowsRemovedByIndexRecheck)));
        }

        BufferUsage own = node.ExclusiveBuffers;
        if ((own.TempWritten > 0 || own.TempRead > 0) && node.Sort is not { SpilledToDisk: true } && node.Hash is not { SpilledToDisk: true })
        {
            findings.Add(new PlanFinding(queryId, node.Id, FindingCode.TempFileIo, FindingSeverity.Info,
                Format("{0} used temporary files ({1:N0} blocks written, {2:N0} read).", PlanGraph.BuildLabel(node), own.TempWritten, own.TempRead)));
        }
    }

    private static void CheckPredicates(PlanNode node, string? queryId, List<PlanFinding> findings)
    {
        if (!node.Kind.IsRelationScan() || node.Filter is null)
        {
            return;
        }

        List<string> wrapped = PredicateExtractor.Extract(node.Filter)
            .Where(p => p.Kind == PredicateKind.FunctionOnColumn)
            .Select(p => p.Column.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (wrapped.Count > 0)
        {
            findings.Add(new PlanFinding(queryId, node.Id, FindingCode.NonSargablePredicate, FindingSeverity.Info,
                Format("Filter applies a function or expression to {0}; a plain B-tree cannot be used. Rewrite the predicate or add an expression index.", string.Join(", ", wrapped))));
        }
    }

    private static string Format(string format, params object[] arguments) => string.Format(CultureInfo.InvariantCulture, format, arguments);
}
