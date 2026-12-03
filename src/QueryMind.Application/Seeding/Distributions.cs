namespace QueryMind.Application.Seeding;

/// <summary>
/// Zipf(s) over ranks 1..n: P(k) ∝ 1 / k^s. Sampling is a binary search over the precomputed CDF, O(log n).
/// Models "a few customers place most orders" and "a few products sell most units".
/// </summary>
public sealed class ZipfDistribution
{
    private readonly double[] _cdf;

    public ZipfDistribution(int count, double exponent)
    {
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Zipf needs at least one rank.");
        }

        if (!double.IsFinite(exponent) || exponent <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(exponent), "Zipf exponent must be positive.");
        }

        Count = count;
        Exponent = exponent;
        _cdf = new double[count];
        double sum = 0;
        for (int k = 1; k <= count; k++)
        {
            sum += 1 / Math.Pow(k, exponent);
            _cdf[k - 1] = sum;
        }

        for (int i = 0; i < count; i++)
        {
            _cdf[i] /= sum;
        }

        _cdf[count - 1] = 1;
    }

    public int Count { get; }

    public double Exponent { get; }

    /// <summary>Probability of rank <paramref name="rank"/> (1-based).</summary>
    public double Probability(int rank)
    {
        if (rank < 1 || rank > Count)
        {
            throw new ArgumentOutOfRangeException(nameof(rank));
        }

        return rank == 1 ? _cdf[0] : _cdf[rank - 1] - _cdf[rank - 2];
    }

    /// <summary>Draws a 1-based rank.</summary>
    public int Sample(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        int index = Array.BinarySearch(_cdf, random.NextDouble());
        return (index >= 0 ? index : ~index) + 1;
    }
}

/// <summary>Pareto (type I) with scale x_m and shape α, optionally capped: heavy-tailed prices and basket values.</summary>
public sealed class ParetoDistribution
{
    public ParetoDistribution(double scale, double shape, double cap = double.PositiveInfinity)
    {
        if (!double.IsFinite(scale) || scale <= 0 || !double.IsFinite(shape) || shape <= 0 || cap < scale)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), "Pareto needs scale > 0, shape > 0 and cap >= scale.");
        }

        Scale = scale;
        Shape = shape;
        Cap = cap;
    }

    public double Scale { get; }

    public double Shape { get; }

    public double Cap { get; }

    public double Sample(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);

        // Inverse CDF; 1 - U is in (0, 1], so the result is finite.
        double value = Scale / Math.Pow(1 - random.NextDouble(), 1 / Shape);
        return Math.Min(value, Cap);
    }
}

/// <summary>Categorical distribution over a fixed set of values.</summary>
public sealed class WeightedChoice<T>
{
    private readonly T[] _values;
    private readonly double[] _cdf;

    public WeightedChoice(IReadOnlyList<(T Value, double Weight)> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0 || options.Any(o => !double.IsFinite(o.Weight) || o.Weight < 0) || options.Sum(o => o.Weight) <= 0)
        {
            throw new ArgumentException("Weighted choice needs at least one option and non-negative weights with a positive sum.", nameof(options));
        }

        _values = options.Select(o => o.Value).ToArray();
        _cdf = new double[options.Count];
        double total = options.Sum(o => o.Weight);
        double running = 0;
        for (int i = 0; i < options.Count; i++)
        {
            running += options[i].Weight / total;
            _cdf[i] = running;
        }

        _cdf[^1] = 1;
    }

    public T Sample(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        int index = Array.BinarySearch(_cdf, random.NextDouble());
        return _values[Math.Min(index >= 0 ? index : ~index, _values.Length - 1)];
    }
}
