using QueryMind.Domain.Analysis;
using QueryMind.Domain.Costing;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Statistics;

namespace QueryMind.Application.Costing;

/// <summary>
/// What-if estimator that re-implements the parts of PostgreSQL's <c>costsize.c</c> / <c>btcostestimate</c>
/// relevant to B-tree index paths: index page reads, the B-tree descent charge, Mackert–Lohman heap page
/// fetches interpolated by column correlation, index-only visibility savings, Sort elimination with Limit
/// short-circuiting and parameterised nested-loop lookups.
/// </summary>
public sealed class AnalyticalCostEstimator : IWhatIfCostEstimator
{
    /// <summary>PostgreSQL DEFAULT_INEQ_SEL.</summary>
    public const double DefaultInequalitySelectivity = 1.0 / 3.0;

    /// <summary>PostgreSQL DEFAULT_RANGE_INEQ_SEL, used for a range bounded on both sides.</summary>
    public const double DefaultRangeSelectivity = 0.005;

    /// <summary>PostgreSQL DEFAULT_EQ_SEL.</summary>
    public const double DefaultEqualitySelectivity = 0.005;

    private readonly PlannerCostParameters _parameters;

    public AnalyticalCostEstimator(PlannerCostParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        parameters.Validate();
        _parameters = parameters;
    }

    public AccessCostEstimate Estimate(ScanAccess access, IndexCandidate candidate, TableStatistics table)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(table);

        double baseline = access.BaselineCost;
        if (!candidate.Relation.Equals(access.Relation) || !table.Relation.Equals(access.Relation))
        {
            return AccessCostEstimate.Unchanged(baseline);
        }

        IndexSizeEstimate size = IndexSizeEstimator.Estimate(candidate, table);
        double rows = Math.Max(1, table.RowCount);
        bool indexOnly = access.RequiredColumns is { } required && candidate.Covers(required);
        double correlation = table.FindColumn(candidate.KeyColumns[0].Column)?.Correlation ?? 0;
        double observedSelectivity = Math.Clamp(access.ObservedRowsPerLoop / rows, 1 / rows, 1);
        int totalQuals = access.Predicates.Count;

        AccessCostEstimate best = AccessCostEstimate.Unchanged(baseline);

        // Path A / B: filter-driven and/or order-providing index scan.
        PrefixMatch match = MatchPrefix(candidate, access.SargablePredicates.Where(p => !p.IsJoinParameter || access.Loops > 1), table, rows);
        int residual = Math.Max(0, totalQuals - match.MatchedPredicates);
        bool providesOrder = access.Order is { } order && ProvidesOrder(candidate, match.EqualityColumns, order.Keys);
        if (match.MatchedColumns > 0)
        {
            double selectivity = residual == 0 ? observedSelectivity : Math.Max(observedSelectivity, match.Selectivity);
            IndexScanCost cost = IndexScan(selectivity, size, table, residual, match.MatchedPredicates, indexOnly, correlation);
            double perLoop = cost.Total;
            double comparable = baseline;
            AccessPath path = indexOnly ? AccessPath.IndexOnlyScan : AccessPath.IndexScan;
            if (providesOrder)
            {
                comparable += access.Order!.SortCostPerLoop * access.Loops;
                path = AccessPath.OrderedIndexScan;
                if (access.Order.LimitRows is double limit)
                {
                    double matchedRows = Math.Max(1, selectivity * rows);
                    perLoop = cost.Startup + ((cost.Total - cost.Startup) * Math.Min(1, limit / matchedRows));
                }
            }

            best = Better(best, new AccessCostEstimate(path, comparable, perLoop * access.Loops, selectivity, match.MatchedColumns));
        }
        else if (providesOrder)
        {
            IndexScanCost full = IndexScan(1, size, table, totalQuals, 0, indexOnly, correlation);
            double perLoop = full.Total;
            if (access.Order!.LimitRows is double limit)
            {
                double fraction = Math.Min(1, limit / Math.Max(1, access.ObservedRowsPerLoop));
                perLoop = full.Startup + ((full.Total - full.Startup) * fraction);
            }

            double comparable = baseline + (access.Order.SortCostPerLoop * access.Loops);
            best = Better(best, new AccessCostEstimate(AccessPath.OrderedIndexScan, comparable, perLoop * access.Loops, 1, 0));
        }

        // Path C: parameterised nested-loop lookups on an equi-join column.
        foreach (JoinOpportunity join in access.Joins)
        {
            if (!string.Equals(candidate.KeyColumns[0].Column, join.Column, StringComparison.Ordinal))
            {
                continue;
            }

            double distinct = table.FindColumn(join.Column)?.ResolveDistinctValues(rows) ?? ColumnStatistics.DefaultDistinctValues;
            double lookupSelectivity = 1 / distinct;
            int matchedPredicates = 1;
            int matchedColumns = 1;
            var byColumn = access.SargablePredicates.Where(p => !p.IsJoinParameter).ToLookup(p => p.Column, StringComparer.Ordinal);
            for (int i = 1; i < candidate.KeyColumns.Count; i++)
            {
                List<ColumnPredicate> predicates = byColumn[candidate.KeyColumns[i].Column].ToList();
                if (!predicates.Exists(p => p.Kind.IsEqualityLike()))
                {
                    break;
                }

                lookupSelectivity *= PredicateSelectivity(predicates, table, rows);
                matchedPredicates += predicates.Count;
                matchedColumns++;
            }

            int joinResidual = Math.Max(0, totalQuals - (matchedPredicates - 1));
            IndexScanCost lookup = IndexScan(lookupSelectivity, size, table, joinResidual, matchedPredicates, indexOnly, correlation);
            double total = join.OuterRows * lookup.Total;
            best = Better(best, new AccessCostEstimate(AccessPath.ParameterizedLookup, join.ReplacedCost, total, lookupSelectivity, matchedColumns));
        }

        return best;
    }

    /// <summary>Cost of an index scan returning a fraction <paramref name="selectivity"/> of the table.</summary>
    internal IndexScanCost IndexScan(
        double selectivity,
        IndexSizeEstimate size,
        TableStatistics table,
        int residualQuals,
        int indexQuals,
        bool indexOnly,
        double correlation)
    {
        double rows = Math.Max(1, table.RowCount);
        double heapPages = Math.Max(1, table.PageCount);
        double tuples = Math.Max(1, Math.Ceiling(selectivity * rows));

        // genericcostestimate: leaf pages proportional to selectivity, each one a random read.
        double indexPages = Math.Max(1, Math.Ceiling(selectivity * size.LeafPages));
        double indexCost = (indexPages * _parameters.RandomPageCost)
            + (tuples * (_parameters.CpuIndexTupleCost + (indexQuals * _parameters.CpuOperatorCost)));

        // btcostestimate: descent comparisons + per-level page charge.
        double startup = (Math.Ceiling(Math.Log2(rows + 1)) * _parameters.CpuOperatorCost)
            + ((size.Height + 1) * 50 * _parameters.CpuOperatorCost);

        double visibilityFraction = indexOnly ? 1 - table.AllVisibleFraction : 1;
        double pagesWorst = IndexPagesFetched(tuples, heapPages, size.TotalPages) * visibilityFraction;
        double maxIo = pagesWorst * _parameters.RandomPageCost;
        double pagesBest = Math.Ceiling(selectivity * heapPages) * visibilityFraction;
        double minIo = pagesBest <= 0 ? 0 : _parameters.RandomPageCost + (Math.Max(0, pagesBest - 1) * _parameters.SeqPageCost);
        double c2 = correlation * correlation;
        double heapIo = maxIo + (c2 * (minIo - maxIo));

        double cpu = tuples * (_parameters.CpuTupleCost + (residualQuals * _parameters.CpuOperatorCost));
        return new IndexScanCost(startup, startup + indexCost + heapIo + cpu);
    }

    /// <summary>Mackert–Lohman approximation of distinct heap pages fetched (PostgreSQL index_pages_fetched).</summary>
    internal double IndexPagesFetched(double tuplesFetched, double pages, double indexPages)
    {
        double t = Math.Max(1, pages);
        double totalPages = Math.Max(1, t + indexPages);
        double b = _parameters.EffectiveCacheSizePages * t / totalPages;
        b = b <= 1 ? 1 : Math.Ceiling(b);
        double n = tuplesFetched;
        double fetched;
        if (t <= b)
        {
            fetched = 2 * t * n / ((2 * t) + n);
            fetched = fetched >= t ? t : Math.Ceiling(fetched);
        }
        else
        {
            double limit = 2 * t * b / ((2 * t) - b);
            fetched = n <= limit ? 2 * t * n / ((2 * t) + n) : b + ((n - limit) * (t - b) / t);
            fetched = Math.Ceiling(fetched);
        }

        return fetched;
    }

    internal static double PredicateSelectivity(IReadOnlyList<ColumnPredicate> predicates, TableStatistics table, double rows)
    {
        ColumnStatistics? stats = predicates.Count == 0 ? null : table.FindColumn(predicates[0].Column);
        double distinct = stats?.ResolveDistinctValues(rows) ?? ColumnStatistics.DefaultDistinctValues;
        double nonNull = 1 - (stats?.NullFraction ?? 0);

        ColumnPredicate? equality = predicates.FirstOrDefault(p => p.Kind == PredicateKind.Equality);
        if (equality is not null)
        {
            return nonNull / distinct;
        }

        ColumnPredicate? inList = predicates.FirstOrDefault(p => p.Kind == PredicateKind.InList);
        if (inList is not null)
        {
            int count = inList.ListSize ?? 10;
            return Math.Min(1, count * nonNull / distinct);
        }

        if (predicates.Any(p => p.Kind == PredicateKind.IsNull))
        {
            return stats?.NullFraction is double nullFraction && nullFraction > 0 ? nullFraction : DefaultEqualitySelectivity;
        }

        bool lower = predicates.Any(p => p.Kind == PredicateKind.Range && p.Operator.StartsWith('>'));
        bool upper = predicates.Any(p => p.Kind == PredicateKind.Range && p.Operator.StartsWith('<'));
        if (lower && upper)
        {
            return DefaultRangeSelectivity;
        }

        return lower || upper ? DefaultInequalitySelectivity : 1;
    }

    private static PrefixMatch MatchPrefix(IndexCandidate candidate, IEnumerable<ColumnPredicate> sargable, TableStatistics table, double rows)
    {
        ILookup<string, ColumnPredicate> byColumn = sargable.ToLookup(p => p.Column, StringComparer.Ordinal);
        double selectivity = 1;
        int matchedColumns = 0;
        int matchedPredicates = 0;
        var equalityColumns = new HashSet<string>(StringComparer.Ordinal);
        foreach (IndexKeyColumn key in candidate.KeyColumns)
        {
            List<ColumnPredicate> predicates = byColumn[key.Column].ToList();
            if (predicates.Count == 0)
            {
                break;
            }

            bool equalityLike = predicates.Exists(p => p.Kind.IsEqualityLike());
            List<ColumnPredicate> used = equalityLike ? predicates.Where(p => p.Kind.IsEqualityLike()).ToList() : predicates;
            selectivity *= PredicateSelectivity(used, table, rows);
            matchedColumns++;
            matchedPredicates += used.Count;
            if (!equalityLike)
            {
                break;
            }

            equalityColumns.Add(key.Column);
        }

        return new PrefixMatch(matchedColumns, matchedPredicates, selectivity, equalityColumns);
    }

    /// <summary>
    /// True when scanning the index (forwards or backwards) yields rows in <paramref name="order"/>: after skipping
    /// key columns pinned by equality, the remaining keys must match the sort keys with uniformly equal or
    /// uniformly reversed directions.
    /// </summary>
    internal static bool ProvidesOrder(IndexCandidate candidate, IReadOnlySet<string> equalityColumns, IReadOnlyList<OrderKey> order)
    {
        int keyIndex = 0;
        bool? reversed = null;
        foreach (OrderKey sortKey in order)
        {
            while (keyIndex < candidate.KeyColumns.Count
                && equalityColumns.Contains(candidate.KeyColumns[keyIndex].Column)
                && !string.Equals(candidate.KeyColumns[keyIndex].Column, sortKey.Column, StringComparison.Ordinal))
            {
                keyIndex++;
            }

            if (keyIndex >= candidate.KeyColumns.Count)
            {
                return false;
            }

            IndexKeyColumn key = candidate.KeyColumns[keyIndex];
            if (!string.Equals(key.Column, sortKey.Column, StringComparison.Ordinal))
            {
                return false;
            }

            if (!equalityColumns.Contains(key.Column))
            {
                bool thisReversed = key.Direction != sortKey.Direction;
                if (reversed is bool r && r != thisReversed)
                {
                    return false;
                }

                reversed = thisReversed;
            }

            keyIndex++;
        }

        return true;
    }

    private static AccessCostEstimate Better(AccessCostEstimate current, AccessCostEstimate candidate)
        => candidate.Benefit > current.Benefit ? candidate : current;

    internal readonly record struct IndexScanCost(double Startup, double Total);

    private sealed record PrefixMatch(int MatchedColumns, int MatchedPredicates, double Selectivity, IReadOnlySet<string> EqualityColumns);
}
