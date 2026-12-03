using Microsoft.Extensions.DependencyInjection;
using QueryMind.Application.Advisor;
using QueryMind.Application.Costing;
using QueryMind.Application.Plans;
using QueryMind.Application.Selection;
using QueryMind.Application.Tests.Support;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Tests;

public sealed class IndexAdvisorTests : IDisposable
{
    private const long MiB = 1024 * 1024;
    private readonly ServiceProvider _services = new ServiceCollection().AddQueryMindApplication().BuildServiceProvider();

    public void Dispose() => _services.Dispose();

    private Workload Workload(double auditLookupFrequency = 1, double auditInsertFrequency = 100_000)
    {
        var builder = _services.GetRequiredService<WorkloadBuilder>();
        return builder.Build(new[]
        {
            new WorkloadQueryInput("orders_by_customer", "SELECT id, total FROM orders WHERE customer_id = $1 AND status = 'shipped'", 5000, Fixture.Load("seq_scan_filter.json")),
            new WorkloadQueryInput("recent_pending", "SELECT id, created_at, total FROM orders o WHERE status = 'pending' ORDER BY created_at DESC LIMIT 20", 200, Fixture.Load("order_limit.json")),
            new WorkloadQueryInput("ship_order", "UPDATE orders SET status = 'shipped' WHERE id = $1", 2000, Fixture.Load("update_by_pk.json")),
            new WorkloadQueryInput("audit_insert", "INSERT INTO audit_log (actor_id, action) VALUES ($1, $2)", auditInsertFrequency, Fixture.Load("insert_values.json")),
            new WorkloadQueryInput(
                "audit_by_actor",
                "SELECT * FROM audit_log WHERE actor_id = $1",
                auditLookupFrequency,
                TestCatalog.SeqScanPlan("audit_log", "audit_log", "(audit_log.actor_id = 42)", 112500, 100, 98, 4999902)),
        });
    }

    private IndexAdvisorReport Recommend(Workload workload, long budgetBytes)
        => _services.GetRequiredService<IndexAdvisor>().Recommend(workload, TestCatalog.Catalog(), new AdvisorOptions(budgetBytes));

    [Fact]
    public void Recommends_read_indexes_and_rejects_write_heavy_table()
    {
        IndexAdvisorReport report = Recommend(Workload(), 512 * MiB);

        Assert.Contains(report.Recommendations, r => r.Candidate.KeyColumns[0].Column == "customer_id");
        Assert.Contains(report.Recommendations, r => r.Candidate.KeyColumns.Any(k => k.Column == "created_at"));
        Assert.DoesNotContain(report.Recommendations, r => r.Candidate.Relation.Equals(TestCatalog.AuditLog));
        Assert.True(report.ImprovementPercent > 90);
        Assert.True(report.NetBenefit > 0);
        Assert.Equal(report.BaselineWorkloadCost - report.NetBenefit, report.OptimizedWorkloadCost, 3);
    }

    [Fact]
    public void Avoids_indexing_columns_that_updates_modify_to_keep_hot_updates()
    {
        IndexAdvisorReport report = Recommend(Workload(), 512 * MiB);

        Assert.All(report.Recommendations, r => Assert.False(r.Candidate.ContainsColumn("status"), r.Candidate.CanonicalKey));
        Assert.Contains(report.CandidateScores, s => s.Profile.Candidate.ContainsColumn("status") && s.WritePenalty > 1000);
    }

    [Fact]
    public void Same_lookup_becomes_worth_indexing_when_reads_dominate()
    {
        IndexAdvisorReport writeHeavy = Recommend(Workload(auditLookupFrequency: 1, auditInsertFrequency: 100_000), 512 * MiB);
        IndexAdvisorReport readHeavy = Recommend(Workload(auditLookupFrequency: 1_000, auditInsertFrequency: 1_000), 512 * MiB);

        Assert.DoesNotContain(writeHeavy.Recommendations, r => r.Candidate.Relation.Equals(TestCatalog.AuditLog));
        IndexRecommendation audit = Assert.Single(readHeavy.Recommendations, r => r.Candidate.Relation.Equals(TestCatalog.AuditLog));
        Assert.Equal("actor_id", audit.Candidate.KeyColumns[0].Column);
        Assert.Contains("audit_by_actor", audit.SourceQueryIds);
    }

    [Fact]
    public void Respects_storage_budget()
    {
        IndexAdvisorReport unlimited = Recommend(Workload(), 512 * MiB);
        long smallest = unlimited.CandidateScores.Min(s => s.Profile.SizeBytes);

        IndexAdvisorReport tight = Recommend(Workload(), smallest - 1);
        IndexAdvisorReport none = Recommend(Workload(), 0);

        Assert.Empty(tight.Recommendations);
        Assert.Empty(none.Recommendations);
        Assert.Equal(0, none.ImprovementPercent);
        Assert.True(unlimited.Selection.Best.Evaluation.SizeBytes <= 512 * MiB);
        Assert.All(unlimited.Selection.Alternatives, a => Assert.True(a.Evaluation.SizeBytes <= 512 * MiB));
    }

    [Fact]
    public void Report_is_explainable()
    {
        IndexAdvisorReport report = Recommend(Workload(), 512 * MiB);

        Assert.Equal(new[] { GreedyIndexSelector.StrategyName, KnapsackIndexSelector.StrategyName }, report.Selection.Alternatives.Select(a => a.Strategy));
        Assert.NotEmpty(report.Selection.Best.Steps);
        Assert.All(report.Recommendations, r => Assert.True(r.MarginalNetBenefit > 0));
        Assert.All(report.Recommendations, r => Assert.StartsWith("CREATE INDEX CONCURRENTLY qm_orders_", r.CreateIndexSql, StringComparison.Ordinal));
        Assert.All(report.Recommendations, r => Assert.StartsWith("SELECT indexrelid, indexname FROM hypopg_create_index('CREATE INDEX", r.HypotheticalIndexSql, StringComparison.Ordinal));
        Assert.Equal(report.CandidateScores.Count, report.CandidateScores.Select(s => s.Profile.Candidate).Distinct().Count());
        Assert.Contains(report.Findings, f => f.QueryId == "orders_by_customer" && f.Code == FindingCode.SelectiveSequentialScan);
        Assert.Equal(5, report.QueryEffects.Count);
        QueryEffect byCustomer = report.QueryEffects.Single(q => q.QueryId == "orders_by_customer");
        Assert.True(byCustomer.ImprovementPercent > 99);
        QueryEffect update = report.QueryEffects.Single(q => q.QueryId == "ship_order");
        Assert.True(update.WritePenalty > 0);
        Assert.Equal(StatementKind.Update, update.Kind);
        Assert.Contains(report.Accesses, a => a.QueryId == "recent_pending" && a.Order is not null);
    }

    [Fact]
    public void Ordered_index_serves_top_n_query()
    {
        IndexAdvisorReport report = Recommend(Workload(), 512 * MiB);

        AccessBenefitRow row = Assert.Single(_services.GetRequiredService<WorkloadCostModelBuilder>()
            .Build(Workload(), report.Accesses, report.CandidateScores.OrderBy(s => s.Profile.Index).Select(s => new Indexing.GeneratedCandidate(s.Profile.Candidate, s.Profile.Origins, s.Profile.SourceQueryIds)).ToList(), TestCatalog.Catalog())
            .Accesses, a => a.Access.QueryId == "recent_pending");
        Assert.Contains(row.Estimates.Values, e => e.Path == AccessPath.OrderedIndexScan);
        IndexRecommendation ordered = report.Recommendations.Single(r => r.Candidate.KeyColumns.Any(k => k.Column == "created_at"));
        Assert.Equal(SortDirection.Ascending, ordered.Candidate.KeyColumns[0].Direction);
    }

    [Fact]
    public void Statistics_free_workload_produces_no_recommendations_but_explains_why()
    {
        IndexAdvisorReport report = _services.GetRequiredService<IndexAdvisor>().Recommend(
            Workload(),
            new QueryMind.Domain.Statistics.StatisticsCatalog(Array.Empty<QueryMind.Domain.Statistics.TableStatistics>()),
            new AdvisorOptions(512 * MiB));

        Assert.Empty(report.Recommendations);
        Assert.Contains(report.SkippedCandidates, s => s.Description == "public.orders");
        Assert.NotEmpty(report.Findings);
    }

    [Fact]
    public void Every_candidate_carries_the_reason_for_its_decision()
    {
        IndexAdvisorReport report = Recommend(Workload(), 512 * MiB);

        Assert.All(report.CandidateScores, s => Assert.Equal(s.Selected, s.Decision == CandidateDecision.Selected));
        Assert.Contains(
            report.CandidateScores,
            s => s.Profile.Candidate.Relation.Equals(TestCatalog.AuditLog) && s.Decision == CandidateDecision.RejectedWritePenalty);
    }

    [Fact]
    public void Budget_rejections_are_labelled_as_budget()
    {
        IndexAdvisorReport unlimited = Recommend(Workload(), 512 * MiB);
        long smallest = unlimited.CandidateScores.Min(s => s.Profile.SizeBytes);

        IndexAdvisorReport tight = Recommend(Workload(), smallest - 1);

        Assert.Contains(tight.CandidateScores, s => s.Decision == CandidateDecision.RejectedBudget);
        Assert.DoesNotContain(tight.CandidateScores, s => s.Decision == CandidateDecision.Selected);
    }

    [Fact]
    public void Write_penalty_weight_tunes_how_much_write_amplification_counts()
    {
        var advisor = _services.GetRequiredService<IndexAdvisor>();
        IndexAdvisorReport ignoreWrites = advisor.Recommend(Workload(), TestCatalog.Catalog(), new AdvisorOptions(512 * MiB) { WritePenaltyWeight = 0 });
        IndexAdvisorReport normal = Recommend(Workload(), 512 * MiB);
        IndexAdvisorReport strict = advisor.Recommend(Workload(), TestCatalog.Catalog(), new AdvisorOptions(512 * MiB) { WritePenaltyWeight = 5 });

        Assert.Contains(ignoreWrites.Recommendations, r => r.Candidate.Relation.Equals(TestCatalog.AuditLog));
        Assert.DoesNotContain(normal.Recommendations, r => r.Candidate.Relation.Equals(TestCatalog.AuditLog));
        Assert.Equal(0, ignoreWrites.WritePenalty);

        CandidateScore Score(IndexAdvisorReport report) => report.CandidateScores.First(s => s.Profile.Candidate.Relation.Equals(TestCatalog.AuditLog));
        Assert.Equal(Score(normal).WritePenalty * 5, Score(strict).WritePenalty, 6);
        Assert.Equal(Score(normal).ReadGain, Score(strict).ReadGain, 6);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(10.5)]
    [InlineData(double.NaN)]
    public void Write_penalty_weight_is_validated(double weight)
        => Assert.Throws<QueryMind.Domain.Common.DomainException>(() => new AdvisorOptions(MiB) { WritePenaltyWeight = weight });

    [Fact]
    public void Decision_reasons_follow_a_fixed_precedence()
    {
        static ConfigurationEvaluation Alone(double read, double write) => new(new[] { 0 }, read, write, MiB, Array.Empty<QueryEffect>());

        Assert.Equal(CandidateDecision.Selected, IndexAdvisor.Decide(true, Alone(0, 10), exceedsRemainingBudget: true));
        Assert.Equal(CandidateDecision.RejectedNoReadGain, IndexAdvisor.Decide(false, Alone(0, 0), exceedsRemainingBudget: true));
        Assert.Equal(CandidateDecision.RejectedWritePenalty, IndexAdvisor.Decide(false, Alone(10, 20), exceedsRemainingBudget: true));
        Assert.Equal(CandidateDecision.RejectedBudget, IndexAdvisor.Decide(false, Alone(20, 10), exceedsRemainingBudget: true));
        Assert.Equal(CandidateDecision.RejectedRedundant, IndexAdvisor.Decide(false, Alone(20, 10), exceedsRemainingBudget: false));
        Assert.Equal(CandidateDecision.RejectedRedundant, IndexAdvisor.Decide(false, Alone(20, 10), exceedsRemainingBudget: true, subsumedBySelected: true));
        Assert.Equal(CandidateDecision.RejectedWritePenalty, IndexAdvisor.Decide(false, Alone(10, 20), exceedsRemainingBudget: false, subsumedBySelected: true));
    }

    [Fact]
    public void Recommendations_never_contain_an_index_subsumed_by_another()
    {
        IndexAdvisorReport report = Recommend(Workload(auditLookupFrequency: 1_000, auditInsertFrequency: 1_000), 512 * MiB);

        foreach (IndexRecommendation a in report.Recommendations)
        {
            Assert.DoesNotContain(report.Recommendations, b => a.Candidate.Subsumes(b.Candidate));
        }

        Assert.All(report.CandidateScores.Where(s => s.SubsumedBy is not null), s =>
        {
            Assert.False(s.Selected);
            Assert.True(s.SubsumedBy!.Subsumes(s.Profile.Candidate));
            Assert.Contains(report.Recommendations, r => r.Candidate.Equals(s.SubsumedBy));
            Assert.True(s.Decision is CandidateDecision.RejectedRedundant or CandidateDecision.RejectedWritePenalty or CandidateDecision.RejectedNoReadGain);
        });
    }
}
