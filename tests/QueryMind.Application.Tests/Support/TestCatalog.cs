using System.Globalization;
using QueryMind.Domain.Common;
using QueryMind.Domain.Statistics;

namespace QueryMind.Application.Tests.Support;

/// <summary>Statistics resembling a small e-commerce database.</summary>
internal static class TestCatalog
{
    public static readonly RelationName Orders = new("public", "orders");
    public static readonly RelationName Customers = new("public", "customers");
    public static readonly RelationName AuditLog = new("public", "audit_log");
    public static readonly RelationName LineItems = new("public", "line_items");
    public static readonly RelationName Events = new("public", "events");

    public static TableStatistics OrdersTable(double allVisible = 0) => new(
        Orders,
        1_000_000,
        8334,
        new[]
        {
            new ColumnStatistics("id", 8, -1, 0, 1.0),
            new ColumnStatistics("customer_id", 8, 100_000, 0, 0.01),
            new ColumnStatistics("status", 9, 5, 0, 0.2),
            new ColumnStatistics("total", 8, -0.5, 0, 0.0),
            new ColumnStatistics("created_at", 8, -1, 0, 0.98),
        },
        new[] { new ExistingIndex("orders_pkey", new[] { "id" }, isUnique: true) },
        allVisible);

    public static TableStatistics CustomersTable() => new(
        Customers,
        100_000,
        1000,
        new[]
        {
            new ColumnStatistics("id", 8, -1, 0, 1.0),
            new ColumnStatistics("name", 20, -0.9, 0, 0.0),
            new ColumnStatistics("country", 3, 200, 0, 0.05),
        },
        new[] { new ExistingIndex("customers_pkey", new[] { "id" }, isUnique: true) });

    public static TableStatistics AuditLogTable() => new(
        AuditLog,
        5_000_000,
        50_000,
        new[]
        {
            new ColumnStatistics("id", 8, -1, 0, 1.0),
            new ColumnStatistics("actor_id", 8, 50_000, 0, 0.0),
            new ColumnStatistics("action", 12, 20, 0, 0.1),
            new ColumnStatistics("created_at", 8, -1, 0, 0.99),
        },
        new[] { new ExistingIndex("audit_log_pkey", new[] { "id" }, isUnique: true) });

    public static TableStatistics LineItemsTable() => new(
        LineItems,
        10_000,
        75,
        new[]
        {
            new ColumnStatistics("id", 8, -1, 0, 1.0),
            new ColumnStatistics("order_id", 8, 2_000, 0, 0.3),
            new ColumnStatistics("quantity", 4, 50, 0, 0.0),
        });

    public static StatisticsCatalog Catalog(double ordersAllVisible = 0) => new(new[]
    {
        OrdersTable(ordersAllVisible), CustomersTable(), AuditLogTable(), LineItemsTable(),
    });

    /// <summary>Builds EXPLAIN ANALYZE JSON for a single sequential scan with a filter.</summary>
    public static string SeqScanPlan(string table, string alias, string filter, double totalCost, double planRows, double actualRows, double removed)
        => string.Format(
            CultureInfo.InvariantCulture,
            """
            [{{"Plan": {{"Node Type": "Seq Scan", "Parallel Aware": false, "Relation Name": "{0}", "Alias": "{1}",
              "Startup Cost": 0.00, "Total Cost": {2}, "Plan Rows": {3}, "Plan Width": 40,
              "Actual Startup Time": 0.01, "Actual Total Time": 120.5, "Actual Rows": {4}, "Actual Loops": 1,
              "Filter": "{5}", "Rows Removed by Filter": {6}, "Shared Hit Blocks": 100, "Shared Read Blocks": 900}},
              "Planning Time": 0.1, "Triggers": [], "Execution Time": 121.0}}]
            """,
            table,
            alias,
            totalCost,
            planRows,
            actualRows,
            filter,
            removed);
}
