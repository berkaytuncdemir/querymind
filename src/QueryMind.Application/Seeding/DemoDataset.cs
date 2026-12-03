using QueryMind.Domain.Common;

namespace QueryMind.Application.Seeding;

/// <summary>Row counts of the demo dataset; scale 1 = 50k customers, 5k products, 1M orders (~2.5M items), 500k events.</summary>
public sealed record DemoDatasetSize(int Customers, int Products, int Orders, int Events)
{
    public const double MinScale = 0.001;

    public const double MaxScale = 5;

    public static DemoDatasetSize FromScale(double scale)
    {
        if (!double.IsFinite(scale) || scale < MinScale || scale > MaxScale)
        {
            throw new DomainException($"Seed scale must be between {MinScale} and {MaxScale}.");
        }

        static int Rows(double baseline, double scale, int minimum) => Math.Max(minimum, (int)Math.Round(baseline * scale));

        // Templates reference customer 4242, product 1234, order 123456 and tenant 42; the floors keep them valid.
        return new DemoDatasetSize(
            Customers: Rows(50_000, scale, 5_000),
            Products: Rows(5_000, scale, 2_000),
            Orders: Rows(1_000_000, scale, 150_000),
            Events: Rows(500_000, scale, 5_000));
    }
}

public sealed record CustomerRow(int Id, string Email, string Country, string Segment, DateTime CreatedAt);

public sealed record ProductRow(int Id, string Sku, string Category, decimal Price);

public readonly record struct OrderItemRow(long OrderId, short LineNo, int ProductId, int Quantity, decimal UnitPrice);

/// <summary>An order with its lines. <see cref="Items"/> is a reused buffer valid until the next row is produced.</summary>
public sealed class OrderRow
{
    internal OrderRow()
    {
    }

    public long Id { get; internal set; }

    public int CustomerId { get; internal set; }

    public string Status { get; internal set; } = string.Empty;

    public decimal Total { get; internal set; }

    public DateTime CreatedAt { get; internal set; }

    public IReadOnlyList<OrderItemRow> Items => _items;

    internal List<OrderItemRow> ItemBuffer => _items;

    private readonly List<OrderItemRow> _items = new(4);
}

public sealed record EventRow(long Id, int TenantId, string EventType, string PayloadJson, DateTime CreatedAt);

/// <summary>
/// Deterministic generator of a realistic e-commerce + event-log dataset. Every table has its own seeded random stream,
/// so tables can be generated (and COPY-ed) concurrently and two databases receive byte-identical data.
/// Skew: customer activity and product popularity are Zipf-distributed, prices and quantities Pareto/heavy-tailed.
/// </summary>
public sealed class DemoDataGenerator
{
    public const int DefaultSeed = 20_241_203;

    /// <summary>Tables created by the seeder, in load order.</summary>
    public static readonly IReadOnlyList<string> Tables = ["customers", "products", "orders", "order_items", "event_log"];

    private static readonly DateTime CustomersFrom = new(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OrdersFrom = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime EventsFrom = new(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly WeightedChoice<string> Countries = new(new (string, double)[]
    {
        ("TR", 30), ("US", 20), ("DE", 15), ("GB", 10), ("FR", 8), ("NL", 6), ("ES", 6), ("IT", 5),
    });

    private static readonly WeightedChoice<string> Segments = new(new (string, double)[] { ("consumer", 85), ("business", 12), ("vip", 3) });

    private static readonly string[] Categories = ["books", "electronics", "garden", "toys", "fashion", "sports", "beauty", "grocery"];

    private static readonly WeightedChoice<string> Statuses = new(new (string, double)[]
    {
        ("delivered", 55), ("shipped", 15), ("paid", 12), ("new", 10), ("cancelled", 8),
    });

    private static readonly WeightedChoice<int> LineCounts = new(new (int, double)[] { (1, 40), (2, 30), (3, 20), (4, 10) });

    private static readonly WeightedChoice<int> Quantities = new(new (int, double)[] { (1, 70), (2, 20), (3, 7), (5, 3) });

    private static readonly WeightedChoice<string> EventTypes = new(new (string, double)[]
    {
        ("click", 50), ("login", 20), ("logout", 14), ("purchase", 11), ("error", 5),
    });

    private readonly int _seed;
    private readonly decimal[] _prices;

    public DemoDataGenerator(DemoDatasetSize size, int seed = DefaultSeed)
    {
        Size = size ?? throw new ArgumentNullException(nameof(size));
        _seed = seed;
        _prices = Products().Select(p => p.Price).ToArray();
    }

    public DemoDatasetSize Size { get; }

    /// <summary>Order lines over all orders: E[lines] = 2.0 with the default line-count weights.</summary>
    public static double ExpectedLinesPerOrder => 2.0;

    public IEnumerable<CustomerRow> Customers()
    {
        var random = Stream(1);
        long span = (long)(OrdersFrom - CustomersFrom).TotalMinutes;
        for (int id = 1; id <= Size.Customers; id++)
        {
            yield return new CustomerRow(
                id,
                $"customer{id}@example.com",
                Countries.Sample(random),
                Segments.Sample(random),
                CustomersFrom.AddMinutes(random.NextInt64(span)));
        }
    }

    public IEnumerable<ProductRow> Products()
    {
        var random = Stream(2);
        var price = new ParetoDistribution(scale: 4.99, shape: 1.3, cap: 4_999);
        for (int id = 1; id <= Size.Products; id++)
        {
            yield return new ProductRow(id, $"SKU-{id:D6}", Categories[random.Next(Categories.Length)], Math.Round((decimal)price.Sample(random), 2));
        }
    }

    /// <summary>Orders with their lines; iterate once per consumer (orders and order_items get identical streams).</summary>
    public IEnumerable<OrderRow> Orders()
    {
        var random = Stream(3);
        var customers = new ZipfDistribution(Size.Customers, 0.9);
        var products = new ZipfDistribution(Size.Products, 0.9);
        long span = (long)TimeSpan.FromDays(366).TotalMinutes;
        var row = new OrderRow();
        for (long id = 1; id <= Size.Orders; id++)
        {
            row.Id = id;
            row.CustomerId = customers.Sample(random);
            row.Status = Statuses.Sample(random);
            row.CreatedAt = OrdersFrom.AddMinutes(random.NextInt64(span));
            row.ItemBuffer.Clear();
            int lines = LineCounts.Sample(random);
            decimal total = 0;
            for (short line = 1; line <= lines; line++)
            {
                int product = products.Sample(random);
                int quantity = Quantities.Sample(random);
                decimal unitPrice = _prices[product - 1];
                row.ItemBuffer.Add(new OrderItemRow(id, line, product, quantity, unitPrice));
                total += unitPrice * quantity;
            }

            row.Total = total;
            yield return row;
        }
    }

    public IEnumerable<EventRow> Events()
    {
        var random = Stream(4);
        var tenants = new ZipfDistribution(200, 1.2);
        for (long id = 1; id <= Size.Events; id++)
        {
            yield return new EventRow(
                id,
                tenants.Sample(random),
                EventTypes.Sample(random),
                $$"""{"session": {{random.Next(1, 10_000)}}, "value": {{random.Next(0, 1_000)}}}""",
                EventsFrom.AddSeconds(id * 2));
        }
    }

    private Random Stream(int table) => new(HashCode.Combine(_seed, table));
}
