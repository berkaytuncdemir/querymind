using QueryMind.Application.Analysis;
using QueryMind.Application.Indexing;
using QueryMind.Application.Plans;
using QueryMind.Application.Tests.Support;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Statistics;

namespace QueryMind.Application.Tests;

public sealed class IndexCandidateGeneratorTests
{
    private readonly IndexCandidateGenerator _generator = new();

    private static IReadOnlyList<ScanAccess> Accesses(string fixture, string queryId = "q1")
        => new ScanAccessExtractor().Extract(queryId, new ExplainJsonParser().Parse(Fixture.Load(fixture)));

    private static List<string> Keys(CandidateGenerationResult result) => result.Candidates.Select(c => c.Candidate.CanonicalKey).ToList();

    [Fact]
    public void Generates_single_composite_and_covering_candidates_for_equality_filter()
    {
        CandidateGenerationResult result = _generator.Generate(Accesses("seq_scan_filter.json"), TestCatalog.Catalog());

        Assert.Equal(
            new[]
            {
                "public.orders(customer_id ASC)",
                "public.orders(customer_id ASC) INCLUDE (id,status,total)",
                "public.orders(customer_id ASC,status ASC)",
                "public.orders(customer_id ASC,status ASC) INCLUDE (id,total)",
                "public.orders(status ASC)",
                "public.orders(status ASC) INCLUDE (customer_id,id,total)",
            },
            Keys(result));
        GeneratedCandidate composite = result.Candidates.Single(c => c.Candidate.CanonicalKey == "public.orders(customer_id ASC,status ASC)");
        Assert.True(composite.Origins.HasFlag(CandidateOrigin.CompositeFilter));
        Assert.Equal(new[] { "q1" }, composite.SourceQueryIds);
    }

    [Fact]
    public void More_selective_equality_column_leads_the_composite()
    {
        CandidateGenerationResult result = _generator.Generate(Accesses("seq_scan_filter.json"), TestCatalog.Catalog());

        Assert.DoesNotContain("public.orders(status ASC,customer_id ASC)", Keys(result));
    }

    [Fact]
    public void Generates_order_providing_candidate_for_sort_and_limit()
    {
        CandidateGenerationResult result = _generator.Generate(Accesses("order_limit.json"), TestCatalog.Catalog());

        GeneratedCandidate ordered = result.Candidates.Single(c => c.Candidate.CanonicalKey == "public.orders(status ASC,created_at DESC)");
        Assert.True(ordered.Origins.HasFlag(CandidateOrigin.OrderBy));
        Assert.Contains("public.orders(status ASC)", Keys(result));
    }

    [Fact]
    public void Generates_join_key_candidates_and_skips_existing_primary_keys()
    {
        CandidateGenerationResult result = _generator.Generate(Accesses("hash_join.json"), TestCatalog.Catalog());

        GeneratedCandidate join = result.Candidates.Single(c => c.Candidate.CanonicalKey == "public.orders(customer_id ASC)");
        Assert.Equal(CandidateOrigin.JoinLookup, join.Origins);
        Assert.Contains("public.customers(country ASC)", Keys(result));
        Assert.DoesNotContain("public.customers(id ASC)", Keys(result));
        Assert.Contains(result.Skipped, s => s.Description == "public.customers(id ASC)" && s.Reason.Contains("customers_pkey", StringComparison.Ordinal));
    }

    [Fact]
    public void Skips_tables_without_statistics_and_tiny_tables()
    {
        IReadOnlyList<ScanAccess> accesses = Accesses("nested_loop_parallel.json").Concat(Accesses("bitmap_sort_spill.json", "q2")).ToList();

        CandidateGenerationResult result = _generator.Generate(accesses, TestCatalog.Catalog(), new CandidateGenerationOptions { MinTablePages = 100 });

        Assert.All(result.Candidates, c => Assert.Equal(TestCatalog.Orders, c.Candidate.Relation));
        Assert.Contains(result.Skipped, s => s.Description == "public.line_items" && s.Reason.Contains("75 pages", StringComparison.Ordinal));
        Assert.Contains(result.Skipped, s => s.Description == "public.events" && s.Reason.Contains("No table statistics", StringComparison.Ordinal));
    }

    [Fact]
    public void Merges_identical_candidates_across_queries()
    {
        IReadOnlyList<ScanAccess> accesses = Accesses("seq_scan_filter.json", "a").Concat(Accesses("hash_join.json", "b")).ToList();

        CandidateGenerationResult result = _generator.Generate(accesses, TestCatalog.Catalog());

        GeneratedCandidate shared = result.Candidates.Single(c => c.Candidate.CanonicalKey == "public.orders(customer_id ASC)");
        Assert.Equal(new[] { "a", "b" }, shared.SourceQueryIds);
        Assert.Equal(CandidateOrigin.EqualityFilter | CandidateOrigin.JoinLookup, shared.Origins);
    }

    [Fact]
    public void Respects_key_width_and_covering_options()
    {
        var access = new ScanAccess(
            "q",
            0,
            TestCatalog.Orders,
            "orders",
            PlanOperatorKind.SeqScan,
            new[]
            {
                new ColumnPredicate("customer_id", PredicateKind.Equality, "="),
                new ColumnPredicate("status", PredicateKind.Equality, "="),
                new ColumnPredicate("total", PredicateKind.Equality, "="),
                new ColumnPredicate("created_at", PredicateKind.Range, ">"),
                new ColumnPredicate("not_a_column", PredicateKind.Equality, "="),
            },
            20000,
            1,
            5,
            requiredColumns: new HashSet<string> { "id", "customer_id", "status", "total", "created_at" });
        var options = new CandidateGenerationOptions { MaxKeyColumns = 2, GenerateCoveringIndexes = false };

        CandidateGenerationResult result = _generator.Generate(new[] { access }, TestCatalog.Catalog(), options);

        Assert.All(result.Candidates, c => Assert.True(c.Candidate.KeyColumns.Count <= 2));
        Assert.All(result.Candidates, c => Assert.Empty(c.Candidate.IncludeColumns));
        Assert.DoesNotContain(result.Candidates, c => c.Candidate.ContainsColumn("not_a_column"));
        Assert.Contains("public.orders(total ASC,created_at ASC)", Keys(result));
    }

    [Fact]
    public void Rejects_invalid_options()
    {
        Assert.Throws<QueryMind.Domain.Common.DomainException>(() =>
            _generator.Generate(Array.Empty<ScanAccess>(), new StatisticsCatalog(Array.Empty<TableStatistics>()), new CandidateGenerationOptions { MaxKeyColumns = 0 }));
    }
}
