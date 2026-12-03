using QueryMind.Application.Advisor;
using QueryMind.Application.Benchmarking;
using QueryMind.Application.Live;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Indexing;

namespace QueryMind.Api.Contracts;

/// <summary>Projects engine results onto stable, front-end friendly JSON shapes.</summary>
public static class ReportMapper
{
    public static object Advisor(IndexAdvisorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new
        {
            report.BaselineWorkloadCost,
            report.OptimizedWorkloadCost,
            report.ImprovementPercent,
            report.ReadGain,
            report.WritePenalty,
            recommendations = report.Recommendations.Select(r => new
            {
                index = r.Candidate.Name,
                definition = r.Candidate.CanonicalKey,
                table = r.Candidate.Relation.QualifiedName,
                shape = IndexShapeDto.From(r.Candidate),
                r.CreateIndexSql,
                r.HypotheticalIndexSql,
                r.EstimatedSizeBytes,
                r.MarginalNetBenefit,
                origins = r.Origins.ToString(),
                r.SourceQueryIds,
            }),
            candidates = report.CandidateScores.Select(s => new
            {
                index = s.Profile.Candidate.Name,
                definition = s.Profile.Candidate.CanonicalKey,
                table = s.Profile.Candidate.Relation.QualifiedName,
                createIndexSql = s.Profile.Candidate.ToCreateIndexSql(concurrently: true),
                origins = s.Profile.Origins.ToString(),
                sourceQueryIds = s.Profile.SourceQueryIds,
                decision = s.Decision,
                subsumedBy = s.SubsumedBy?.Name,
                sizeBytes = s.Profile.SizeBytes,
                s.ReadGain,
                s.WritePenalty,
                s.NetBenefit,
                s.NetBenefitPerMegabyte,
                s.Selected,
            }),
            strategies = report.Selection.Alternatives.Select(a => new
            {
                a.Strategy,
                netBenefit = a.Evaluation.NetBenefit,
                sizeBytes = a.Evaluation.SizeBytes,
                indexes = a.Evaluation.Selected.Select(i => report.CandidateScores.First(s => s.Profile.Index == i).Profile.Candidate.CanonicalKey),
                a.Steps,
            }),
            winningStrategy = report.Selection.Best.Strategy,
            queries = report.QueryEffects.Select(q => new
            {
                q.QueryId,
                kind = q.Kind.ToString(),
                q.Frequency,
                q.BaselineCost,
                q.NewCost,
                q.ReadGain,
                q.WritePenalty,
                q.ImprovementPercent,
            }),
            skipped = report.SkippedCandidates,
            report.Findings,
        };
    }

    public static object Live(LiveAdvisorResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new
        {
            advisor = Advisor(result.Report),
            verification = result.Verification is null ? null : WhatIf(result.Verification),
            tables = result.Statistics.Tables.Select(t => new
            {
                table = t.Relation.QualifiedName,
                t.RowCount,
                t.PageCount,
                t.AllVisibleFraction,
                existingIndexes = t.ExistingIndexes,
            }),
        };
    }

    public static object WhatIf(WhatIfSimulationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new
        {
            report.HypoPgVersion,
            report.BaselineWorkloadCost,
            report.HypotheticalWorkloadCost,
            report.ImprovementPercent,
            report.TotalHypotheticalSizeBytes,
            report.RemainingHypotheticalIndexes,
            durationMs = report.Duration.TotalMilliseconds,
            queries = report.Queries.Select(q => new
            {
                q.QueryId,
                q.Frequency,
                q.BaselineCost,
                q.HypotheticalCost,
                q.CostReduction,
                q.ImprovementPercent,
                q.UsedIndexes,
                q.UsedGenericPlan,
                q.BaselinePlanJson,
                q.HypotheticalPlanJson,
            }),
            indexes = report.Indexes.Select(i => new
            {
                definition = i.Candidate.CanonicalKey,
                createIndexSql = i.Candidate.ToCreateIndexSql(concurrently: true),
                i.HypotheticalName,
                i.EstimatedSizeBytes,
                i.UsedByPlanner,
                i.UsedByQueryIds,
                i.IsolatedWeightedCostReduction,
            }),
        };
    }

    public static object Benchmark(ShadowBenchmarkReport report, WhatIfSimulationReport? whatIf = null, IndexAdvisorReport? advisor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new
        {
            whatIf = whatIf is null ? null : WhatIf(whatIf),
            advisor = advisor is null ? null : Advisor(advisor),
            report.ShadowDatabase,
            report.Iterations,
            report.WarmupIterations,
            report.WeightedBeforeMs,
            report.WeightedAfterMs,
            report.ImprovementPercent,
            report.TotalIndexSizeBytes,
            report.AllCreatedIndexesDropped,
            durationMs = report.Duration.TotalMilliseconds,
            queries = report.Queries.Select(q => new
            {
                q.QueryId,
                q.Frequency,
                q.IsWrite,
                q.ImprovementPercent,
                speedup = double.IsFinite(q.Speedup) ? q.Speedup : (double?)null,
                q.BlocksSaved,
                before = Measurement(q.Before),
                after = Measurement(q.After),
            }),
            indexes = report.Indexes.Select(i => new
            {
                definition = i.Candidate.CanonicalKey,
                createIndexSql = i.Candidate.ToCreateIndexSql(concurrently: true),
                i.IndexName,
                i.SizeBytes,
                i.BuildTimeMs,
                i.PreExisting,
                i.Dropped,
            }),
        };
    }

    public static IReadOnlyList<IndexCandidate> Candidates(IReadOnlyList<IndexDefinitionDto>? indexes)
        => indexes is null ? [] : indexes.Select(i => i.ToDomain()).ToList();

    private static object Measurement(ExecutionMeasurement m) => new
    {
        m.MedianExecutionMs,
        m.MinExecutionMs,
        m.MaxExecutionMs,
        m.MedianPlanningMs,
        m.SharedHitBlocks,
        m.SharedReadBlocks,
        m.SharedHitRatio,
        m.PlannerTotalCost,
        m.IndexesUsed,
        m.PlanJson,
    };
}
