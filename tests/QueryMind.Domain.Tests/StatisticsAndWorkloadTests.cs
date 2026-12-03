using QueryMind.Domain.Common;
using QueryMind.Domain.Costing;
using QueryMind.Domain.Statistics;
using QueryMind.Domain.Workloads;

namespace QueryMind.Domain.Tests;

public sealed class StatisticsAndWorkloadTests
{
    private static readonly RelationName Orders = new("public", "orders");

    [Theory]
    [InlineData(50, 1000, 50)]
    [InlineData(-1, 1000, 1000)]
    [InlineData(-0.25, 1000, 250)]
    [InlineData(5000, 1000, 1000)]
    [InlineData(-0.5, 0, 1)]
    public void Resolves_n_distinct(double nDistinct, double rows, double expected)
    {
        Assert.Equal(expected, new ColumnStatistics("c", 4, nDistinct).ResolveDistinctValues(rows));
    }

    [Theory]
    [InlineData(0, 1, 0, 0)]
    [InlineData(4, 0, 0, 0)]
    [InlineData(4, -2, 0, 0)]
    [InlineData(4, 1, 1.5, 0)]
    [InlineData(4, 1, 0, 2)]
    public void Rejects_invalid_column_statistics(int width, double distinct, double nullFraction, double correlation)
    {
        Assert.Throws<DomainException>(() => new ColumnStatistics("c", width, distinct, nullFraction, correlation));
    }

    [Fact]
    public void Table_statistics_lookup_and_validation()
    {
        var table = new TableStatistics(Orders, 10, 1, new[] { new ColumnStatistics("a", 4, 2) }, new[] { new ExistingIndex("pk", new[] { "a" }, new[] { "b" }) });

        Assert.NotNull(table.FindColumn("a"));
        Assert.Null(table.FindColumn("b"));
        Assert.True(table.HasColumn("a"));
        Assert.False(table.HasColumn("b"));
        Assert.True(new TableStatistics(Orders, 10, 1).HasColumn("anything"));
        Assert.Equal(new[] { "a", "b" }, table.ExistingIndexes[0].AllColumns);
        Assert.Throws<DomainException>(() => new TableStatistics(Orders, -1, 1));
        Assert.Throws<DomainException>(() => new TableStatistics(Orders, 1, -1));
        Assert.Throws<DomainException>(() => new TableStatistics(Orders, 1, 1, allVisibleFraction: 2));
        Assert.Throws<DomainException>(() => new TableStatistics(Orders, 1, 1, new[] { new ColumnStatistics("a", 4, 2), new ColumnStatistics("a", 4, 2) }));
        Assert.Throws<DomainException>(() => new ExistingIndex("x", Array.Empty<string>()));
    }

    [Fact]
    public void Catalog_rejects_duplicates()
    {
        var table = new TableStatistics(Orders, 10, 1);

        Assert.Same(table, new StatisticsCatalog(new[] { table }).Find(Orders));
        Assert.Null(new StatisticsCatalog(new[] { table }).Find(new RelationName("public", "other")));
        Assert.Throws<DomainException>(() => new StatisticsCatalog(new[] { table, new TableStatistics(Orders, 1, 1) }));
    }

    [Fact]
    public void Workload_queries_validate_invariants()
    {
        Assert.Throws<DomainException>(() => new WorkloadQuery("", "SELECT 1", StatementKind.Select, 1));
        Assert.Throws<DomainException>(() => new WorkloadQuery("a", "SELECT 1", StatementKind.Select, 0));
        Assert.Throws<DomainException>(() => new WorkloadQuery("a", "SELECT 1", StatementKind.Select, double.PositiveInfinity));
        Assert.Throws<DomainException>(() => new WorkloadQuery("a", "DELETE FROM t", StatementKind.Delete, 1));
        Assert.Throws<DomainException>(() => new WorkloadQuery("a", "DELETE FROM t", StatementKind.Delete, 1, targetRelation: Orders, rowsAffectedPerExecution: -1));
        Assert.True(new WorkloadQuery("a", "DELETE FROM t", StatementKind.Delete, 1, targetRelation: Orders).IsWrite);
    }

    [Fact]
    public void Workload_computes_write_ratio_and_rejects_duplicates()
    {
        var read = new WorkloadQuery("r", "SELECT 1", StatementKind.Select, 3);
        var write = new WorkloadQuery("w", "INSERT INTO orders VALUES (1)", StatementKind.Insert, 1, targetRelation: Orders);

        var workload = new Workload(new[] { read, write });

        Assert.Equal(0.25, workload.WriteRatio);
        Assert.Throws<DomainException>(() => new Workload(Array.Empty<WorkloadQuery>()));
        Assert.Throws<DomainException>(() => new Workload(new[] { read, read }));
    }

    [Fact]
    public void Cost_parameters_validate()
    {
        PlannerCostParameters.Default.Validate();
        WriteCostParameters.Default.Validate();
        Assert.Throws<DomainException>(() => new PlannerCostParameters { CpuTupleCost = -1 }.Validate());
        Assert.Throws<DomainException>(() => new WriteCostParameters { AutovacuumScaleFactor = 0 }.Validate());
        Assert.Throws<DomainException>(() => new WriteCostParameters { RandomLeafWriteFraction = 1.5 }.Validate());
    }
}
