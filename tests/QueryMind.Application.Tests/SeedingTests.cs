using QueryMind.Application.Seeding;
using QueryMind.Domain.Common;

namespace QueryMind.Application.Tests;

public sealed class SeedingTests
{
    [Fact]
    public void Zipf_probabilities_follow_the_power_law_and_sum_to_one()
    {
        var zipf = new ZipfDistribution(1000, 1.0);

        double total = Enumerable.Range(1, 1000).Sum(zipf.Probability);
        Assert.Equal(1, total, 9);
        Assert.Equal(2, zipf.Probability(1) / zipf.Probability(2), 9);
        Assert.Equal(10, zipf.Probability(1) / zipf.Probability(10), 9);
    }

    [Fact]
    public void Zipf_samples_match_the_distribution()
    {
        var zipf = new ZipfDistribution(100, 1.1);
        var random = new Random(7);
        int[] counts = new int[101];
        const int Draws = 200_000;
        for (int i = 0; i < Draws; i++)
        {
            counts[zipf.Sample(random)]++;
        }

        Assert.Equal(0, counts[0]);
        Assert.InRange(counts[1] / (double)Draws, zipf.Probability(1) * 0.97, zipf.Probability(1) * 1.03);
        Assert.InRange(counts[50] / (double)Draws, zipf.Probability(50) * 0.8, zipf.Probability(50) * 1.2);
    }

    [Fact]
    public void Pareto_respects_scale_cap_and_heavy_tail()
    {
        var pareto = new ParetoDistribution(scale: 10, shape: 1.5, cap: 1000);
        var random = new Random(11);
        double[] samples = Enumerable.Range(0, 100_000).Select(_ => pareto.Sample(random)).Order().ToArray();

        Assert.All(samples, s => Assert.InRange(s, 10, 1000));
        // Median of Pareto(x_m, α) is x_m · 2^(1/α).
        Assert.InRange(samples[samples.Length / 2], 10 * Math.Pow(2, 1 / 1.5) * 0.97, 10 * Math.Pow(2, 1 / 1.5) * 1.03);
        Assert.True(samples[^1] > 50 * samples[samples.Length / 2]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void Distributions_reject_invalid_parameters(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ZipfDistribution(10, value));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ParetoDistribution(value, 1));
        Assert.Throws<ArgumentException>(() => new WeightedChoice<string>(new[] { ("a", value) }));
    }

    [Fact]
    public void Dataset_size_scales_and_keeps_template_ids_valid()
    {
        DemoDatasetSize full = DemoDatasetSize.FromScale(1);
        Assert.Equal(new DemoDatasetSize(50_000, 5_000, 1_000_000, 500_000), full);

        DemoDatasetSize tiny = DemoDatasetSize.FromScale(DemoDatasetSize.MinScale);
        Assert.True(tiny.Customers >= 4242 && tiny.Products >= 1234 && tiny.Orders >= 123_456);

        Assert.Throws<DomainException>(() => DemoDatasetSize.FromScale(DemoDatasetSize.MaxScale + 1));
        Assert.Throws<DomainException>(() => DemoDatasetSize.FromScale(0));
    }

    [Fact]
    public void Generator_is_deterministic_and_consistent()
    {
        var size = new DemoDatasetSize(Customers: 5_000, Products: 2_000, Orders: 20_000, Events: 2_000);
        var a = new DemoDataGenerator(size);
        var b = new DemoDataGenerator(size);

        Assert.Equal(a.Customers().Take(100), b.Customers().Take(100));
        Assert.Equal(a.Events().Take(100), b.Events().Take(100));
        Assert.Equal(a.Orders().Take(500).Select(o => (o.Id, o.CustomerId, o.Total)).ToList(), b.Orders().Take(500).Select(o => (o.Id, o.CustomerId, o.Total)).ToList());

        Dictionary<int, decimal> prices = a.Products().ToDictionary(p => p.Id, p => p.Price);
        Assert.All(prices.Values, p => Assert.InRange(p, 4.99m, 4_999m));
        foreach (OrderRow order in a.Orders().Take(2_000))
        {
            Assert.InRange(order.Items.Count, 1, 4);
            Assert.Equal(order.Items.Sum(i => i.UnitPrice * i.Quantity), order.Total);
            Assert.All(order.Items, i => Assert.Equal(prices[i.ProductId], i.UnitPrice));
            Assert.InRange(order.CustomerId, 1, size.Customers);
        }

        Assert.Equal(size.Events, a.Events().Count());
        Assert.Contains("\"session\"", a.Events().First().PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Order_activity_is_skewed_towards_few_customers()
    {
        var generator = new DemoDataGenerator(DemoDatasetSize.FromScale(0.2));
        Dictionary<int, int> perCustomer = generator.Orders().GroupBy(o => o.CustomerId).ToDictionary(g => g.Key, g => g.Count());
        int orders = perCustomer.Values.Sum();
        int topOnePercent = perCustomer.Values.OrderDescending().Take(generator.Size.Customers / 100).Sum();

        // Pareto-like: the top 1% of customers place a large share of all orders, far above a uniform 1%.
        Assert.InRange(topOnePercent / (double)orders, 0.25, 0.6);
        Assert.Contains(generator.Orders().Take(10_000), o => o.Status == "cancelled");
    }
}
