using QueryMind.Application.Plans;
using QueryMind.Application.Tests.Support;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Tests;

public sealed class PlanBottleneckDetectorTests
{
    private readonly ExplainJsonParser _parser = new();
    private readonly PlanBottleneckDetector _detector = new();

    private IReadOnlyList<PlanFinding> Analyze(string fixture) => _detector.Analyze(_parser.Parse(Fixture.Load(fixture)), "q");

    [Fact]
    public void Flags_selective_sequential_scan_as_critical()
    {
        IReadOnlyList<PlanFinding> findings = Analyze("seq_scan_filter.json");

        PlanFinding finding = findings.Single(f => f.Code == FindingCode.SelectiveSequentialScan);
        Assert.Equal(FindingSeverity.Critical, finding.Severity);
        Assert.Equal(0, finding.NodeId);
        Assert.Equal("q", finding.QueryId);
        Assert.Contains("Seq Scan on orders", finding.Message, StringComparison.Ordinal);
        Assert.Contains(findings, f => f.Code == FindingCode.LowCacheHitRatio);
        Assert.Equal(FindingSeverity.Critical, findings[0].Severity);
    }

    [Fact]
    public void Flags_repeated_inner_sequential_scan()
    {
        IReadOnlyList<PlanFinding> findings = Analyze("nested_loop_parallel.json");

        PlanFinding repeated = findings.Single(f => f.Code == FindingCode.RepeatedSequentialScan);
        Assert.Equal(3, repeated.NodeId);
        Assert.Equal(FindingSeverity.Critical, repeated.Severity);
    }

    [Fact]
    public void Flags_spills_lossy_bitmaps_misestimates_and_expression_predicates()
    {
        IReadOnlyList<PlanFinding> findings = Analyze("bitmap_sort_spill.json");

        Assert.Contains(findings, f => f.Code == FindingCode.SortSpilledToDisk && f.NodeId == 0);
        Assert.Contains(findings, f => f.Code == FindingCode.LossyBitmapHeapScan && f.NodeId == 1);
        Assert.Contains(findings, f => f.Code == FindingCode.NonSargablePredicate && f.Message.Contains("country", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, f => f.Code == FindingCode.TempFileIo);
    }

    [Fact]
    public void Flags_row_misestimate()
    {
        IReadOnlyList<PlanFinding> findings = Analyze("order_limit.json");

        Assert.DoesNotContain(findings, f => f.Code == FindingCode.RowEstimateMismatch && f.NodeId == 2);
        PlanFinding sortEstimate = findings.Single(f => f.Code == FindingCode.RowEstimateMismatch);
        Assert.Equal(1, sortEstimate.NodeId);
        Assert.Equal(FindingSeverity.Critical, sortEstimate.Severity);
    }

    [Fact]
    public void Healthy_point_lookup_has_no_warnings()
    {
        IReadOnlyList<PlanFinding> findings = Analyze("update_by_pk.json");

        Assert.DoesNotContain(findings, f => f.Severity != FindingSeverity.Info);
    }

    [Fact]
    public void Plan_graph_marks_critical_path_and_time_shares()
    {
        PlanGraph graph = PlanGraph.Build(_parser.Parse(Fixture.Load("hash_join.json")));

        Assert.Equal(new[] { 0, 1 }, graph.CriticalPath);
        Assert.Equal(3, graph.Edges.Count);
        Assert.Equal("Seq Scan on orders o", graph.Nodes[1].Label);
        Assert.True(graph.Nodes[1].IsOnCriticalPath);
        Assert.False(graph.Nodes[3].IsOnCriticalPath);
        Assert.Equal(2, graph.Nodes[3].Depth);
        Assert.Equal(1_000_000, graph.Edges.Single(e => e.TargetId == 1).Rows);
        double totalShare = graph.Nodes.Sum(n => n.ExclusiveTimePercent ?? 0);
        Assert.InRange(totalShare, 99.9, 100.1);
    }
}
