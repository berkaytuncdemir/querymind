using System.Text;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Statistics;

namespace QueryMind.Domain.Tests;

public sealed class IndexingTests
{
    private static readonly RelationName Orders = new("public", "orders");

    private static TableStatistics Table(double rows, params ColumnStatistics[] columns) => new(Orders, rows, (long)(rows / 100), columns);

    [Fact]
    public void Backward_equivalent_indexes_are_equal()
    {
        var descending = new IndexCandidate(Orders, new[] { new IndexKeyColumn("a", SortDirection.Descending), new IndexKeyColumn("b") });
        var ascending = new IndexCandidate(Orders, new[] { new IndexKeyColumn("a"), new IndexKeyColumn("b", SortDirection.Descending) });

        Assert.Equal(ascending, descending);
        Assert.Equal(ascending.GetHashCode(), descending.GetHashCode());
        Assert.Equal("public.orders(a ASC,b DESC)", descending.CanonicalKey);
        Assert.Equal(SortDirection.Ascending, descending.KeyColumns[0].Direction);
    }

    [Fact]
    public void Include_columns_are_sorted_deduplicated_and_exclude_keys()
    {
        var index = new IndexCandidate(Orders, new[] { new IndexKeyColumn("a") }, new[] { "z", "a", "m", "z" });

        Assert.Equal(new[] { "m", "z" }, index.IncludeColumns);
        Assert.True(index.Covers(new[] { "a", "m" }));
        Assert.False(index.Covers(new[] { "a", "q" }));
        Assert.True(index.ContainsColumn("z"));
    }

    [Fact]
    public void Generates_create_index_and_hypopg_sql()
    {
        var index = new IndexCandidate(new RelationName("sales", "Order Items"), new[] { new IndexKeyColumn("order_id"), new IndexKeyColumn("created_at", SortDirection.Descending) }, new[] { "qty" });

        Assert.Equal(
            $"CREATE INDEX {index.Name} ON sales.\"Order Items\" USING btree (order_id, created_at DESC) INCLUDE (qty)",
            index.ToCreateIndexSql());
        Assert.StartsWith("CREATE INDEX CONCURRENTLY ", index.ToCreateIndexSql(concurrently: true), StringComparison.Ordinal);

        var quoted = new IndexCandidate(new RelationName("public", "o'brien"), new[] { new IndexKeyColumn("a") });
        Assert.Contains("hypopg_create_index('CREATE INDEX", quoted.ToHypotheticalIndexSql(), StringComparison.Ordinal);
        Assert.Contains("\"o''brien\"", quoted.ToHypotheticalIndexSql(), StringComparison.Ordinal);
    }

    [Fact]
    public void Names_are_deterministic_and_fit_namedatalen()
    {
        string longColumn = new('x', 80);
        var index = new IndexCandidate(Orders, new[] { new IndexKeyColumn(longColumn), new IndexKeyColumn("Weird Col") });
        var same = new IndexCandidate(Orders, new[] { new IndexKeyColumn(longColumn), new IndexKeyColumn("Weird Col") });
        var other = new IndexCandidate(Orders, new[] { new IndexKeyColumn(longColumn), new IndexKeyColumn("weird_col2") });

        Assert.True(Encoding.UTF8.GetByteCount(index.Name) <= IndexCandidate.MaxIdentifierLength);
        Assert.Equal(same.Name, index.Name);
        Assert.NotEqual(other.Name, index.Name);
        Assert.Matches("^qm_orders_x+_[0-9a-f]{8}$", index.Name);
        Assert.StartsWith("qm_orders_a_cov_", new IndexCandidate(Orders, new[] { new IndexKeyColumn("a") }, new[] { "b" }).Name, StringComparison.Ordinal);
    }

    [Fact]
    public void Detects_key_prefixes()
    {
        var index = new IndexCandidate(Orders, new[] { new IndexKeyColumn("a"), new IndexKeyColumn("b") });

        Assert.True(index.IsKeyPrefixOf(new[] { "a", "b", "c" }));
        Assert.False(index.IsKeyPrefixOf(new[] { "a" }));
        Assert.False(index.IsKeyPrefixOf(new[] { "b", "a" }));
    }

    [Fact]
    public void Rejects_invalid_candidates()
    {
        Assert.Throws<DomainException>(() => new IndexCandidate(Orders, Array.Empty<IndexKeyColumn>()));
        Assert.Throws<DomainException>(() => new IndexCandidate(Orders, new[] { new IndexKeyColumn("a"), new IndexKeyColumn("a", SortDirection.Descending) }));
        Assert.Throws<DomainException>(() => new IndexCandidate(Orders, new[] { new IndexKeyColumn(" ") }));
    }

    [Fact]
    public void Size_estimate_matches_btree_layout()
    {
        TableStatistics table = Table(1_000_000, new ColumnStatistics("id", 8, -1));

        IndexSizeEstimate size = IndexSizeEstimator.Estimate(new[] { "id" }, table);

        // MAXALIGN(8 + 8) + 4 = 20 bytes per tuple; floor(8152 * 0.9 / 20) = 366 tuples per leaf.
        Assert.Equal(20, size.TupleSizeBytes);
        Assert.Equal(366, size.TuplesPerLeafPage);
        Assert.Equal(2733, size.LeafPages);
        Assert.Equal(2, size.Height);
        Assert.Equal(size.TotalPages * 8192, size.SizeBytes);
        Assert.InRange(size.SizeBytes / (1024.0 * 1024.0), 21, 23);
    }

    [Fact]
    public void Size_grows_with_rows_and_width()
    {
        var columns = new[] { new ColumnStatistics("a", 8, 10), new ColumnStatistics("b", 32, 10) };

        long small = IndexSizeEstimator.Estimate(new[] { "a" }, Table(100_000, columns)).SizeBytes;
        long more = IndexSizeEstimator.Estimate(new[] { "a" }, Table(1_000_000, columns)).SizeBytes;
        long wider = IndexSizeEstimator.Estimate(new[] { "a", "b" }, Table(100_000, columns)).SizeBytes;
        long unknown = IndexSizeEstimator.Estimate(new[] { "missing" }, Table(100_000, columns)).SizeBytes;

        Assert.True(more > small * 9);
        Assert.True(wider > small);
        Assert.Equal(small, unknown);
        Assert.Equal(2, IndexSizeEstimator.Estimate(new[] { "a" }, Table(0, columns)).TotalPages);
    }

    private static IndexCandidate Index(string[] keys, string[]? include = null, RelationName? table = null, SortDirection second = SortDirection.Ascending)
        => new(table ?? Orders, keys.Select((k, i) => new IndexKeyColumn(k, i == 1 ? second : SortDirection.Ascending)), include);

    [Fact]
    public void Covering_index_subsumes_the_plain_index_on_its_key()
    {
        IndexCandidate covering = Index(["email"], ["country", "id"]);
        IndexCandidate plain = Index(["email"]);

        Assert.True(covering.Subsumes(plain));
        Assert.False(plain.Subsumes(covering));
    }

    [Fact]
    public void Wider_key_subsumes_its_prefix_and_an_include_that_it_stores_as_a_key()
    {
        IndexCandidate wide = Index(["customer_id", "created_at"]);

        Assert.True(wide.Subsumes(Index(["customer_id"])));
        Assert.True(wide.Subsumes(Index(["customer_id"], ["created_at"])));
        Assert.False(wide.Subsumes(Index(["customer_id"], ["total"])));
    }

    [Fact]
    public void Subsumption_requires_a_matching_leading_prefix_direction_and_table()
    {
        Assert.False(Index(["created_at", "customer_id"]).Subsumes(Index(["customer_id"])));
        Assert.False(Index(["a", "b"], second: SortDirection.Descending).Subsumes(Index(["a", "b"])));
        Assert.True(Index(["a", "b", "c"], second: SortDirection.Descending).Subsumes(Index(["a", "b"], second: SortDirection.Descending)));
        Assert.False(Index(["a", "b"]).Subsumes(Index(["a"], table: new RelationName("public", "customers"))));
    }

    [Fact]
    public void An_index_does_not_subsume_itself()
    {
        Assert.False(Index(["a"], ["b"]).Subsumes(Index(["a"], ["b"])));
    }
}
