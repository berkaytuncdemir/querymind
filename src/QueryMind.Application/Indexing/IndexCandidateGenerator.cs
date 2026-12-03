using QueryMind.Domain.Analysis;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Statistics;

namespace QueryMind.Application.Indexing;

/// <summary>Why a candidate was proposed.</summary>
[Flags]
public enum CandidateOrigin
{
    None = 0,
    EqualityFilter = 1,
    RangeFilter = 2,
    CompositeFilter = 4,
    OrderBy = 8,
    JoinLookup = 16,
    Covering = 32,
}

/// <summary>A deduplicated candidate with the scans that motivated it.</summary>
public sealed record GeneratedCandidate(IndexCandidate Candidate, CandidateOrigin Origins, IReadOnlyList<string> SourceQueryIds);

/// <summary>A candidate (or relation) that was deliberately not proposed.</summary>
public sealed record SkippedCandidate(string Description, string Reason);

public sealed record CandidateGenerationResult(IReadOnlyList<GeneratedCandidate> Candidates, IReadOnlyList<SkippedCandidate> Skipped);

/// <summary>
/// Syntactic candidate enumeration in the spirit of DB2 Advisor / Microsoft DTA: for every scan derive
/// single-column indexes on sargable columns, composite "equality columns first, then one range column"
/// indexes, order-providing indexes for an explicit Sort, join-key indexes for parameterised nested loops,
/// and covering INCLUDE variants. Candidates duplicating an existing index prefix are dropped.
/// </summary>
public sealed class IndexCandidateGenerator
{
    public CandidateGenerationResult Generate(IEnumerable<ScanAccess> accesses, StatisticsCatalog statistics, CandidateGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(accesses);
        ArgumentNullException.ThrowIfNull(statistics);
        options ??= CandidateGenerationOptions.Default;
        options.Validate();

        var merged = new Dictionary<IndexCandidate, (CandidateOrigin Origins, SortedSet<string> Queries)>();
        var skipped = new List<SkippedCandidate>();
        var reportedRelations = new HashSet<RelationName>();

        foreach (ScanAccess access in accesses)
        {
            TableStatistics? table = statistics.Find(access.Relation);
            if (table is null)
            {
                if (reportedRelations.Add(access.Relation))
                {
                    skipped.Add(new SkippedCandidate(access.Relation.QualifiedName, "No table statistics available."));
                }

                continue;
            }

            if (table.PageCount < options.MinTablePages)
            {
                if (reportedRelations.Add(access.Relation))
                {
                    skipped.Add(new SkippedCandidate(access.Relation.QualifiedName, $"Table has only {table.PageCount} pages; a sequential scan is already optimal."));
                }

                continue;
            }

            foreach ((IndexCandidate candidate, CandidateOrigin origin) in Enumerate(access, table, options))
            {
                string? redundancy = RedundancyReason(candidate, table);
                if (redundancy is not null)
                {
                    skipped.Add(new SkippedCandidate(candidate.CanonicalKey, redundancy));
                    continue;
                }

                if (!merged.TryGetValue(candidate, out var entry))
                {
                    entry = (CandidateOrigin.None, new SortedSet<string>(StringComparer.Ordinal));
                }

                entry.Queries.Add(access.QueryId);
                merged[candidate] = (entry.Origins | origin, entry.Queries);
            }
        }

        List<GeneratedCandidate> candidates = merged
            .Select(kv => new GeneratedCandidate(kv.Key, kv.Value.Origins, kv.Value.Queries.ToList()))
            .OrderBy(c => c.Candidate.CanonicalKey, StringComparer.Ordinal)
            .ToList();
        List<SkippedCandidate> distinctSkipped = skipped
            .DistinctBy(s => s.Description, StringComparer.Ordinal)
            .ToList();
        return new CandidateGenerationResult(candidates, distinctSkipped);
    }

    private static IEnumerable<(IndexCandidate Candidate, CandidateOrigin Origin)> Enumerate(ScanAccess access, TableStatistics table, CandidateGenerationOptions options)
    {
        double rows = Math.Max(1, table.RowCount);
        var basics = new List<(List<IndexKeyColumn> Keys, CandidateOrigin Origin)>();

        List<ColumnPredicate> sargable = access.SargablePredicates.Where(p => table.HasColumn(p.Column)).ToList();
        List<string> equalityColumns = sargable
            .Where(p => p.Kind.IsEqualityLike())
            .Select(p => p.Column)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(c => table.FindColumn(c)?.ResolveDistinctValues(rows) ?? ColumnStatistics.DefaultDistinctValues)
            .ThenBy(c => c, StringComparer.Ordinal)
            .ToList();
        List<string> rangeColumns = sargable
            .Where(p => p.Kind == PredicateKind.Range && !equalityColumns.Contains(p.Column, StringComparer.Ordinal))
            .Select(p => p.Column)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        foreach (string column in equalityColumns)
        {
            basics.Add((Keys(column), CandidateOrigin.EqualityFilter));
        }

        foreach (string column in rangeColumns)
        {
            basics.Add((Keys(column), CandidateOrigin.RangeFilter));
        }

        if (equalityColumns.Count >= 2)
        {
            basics.Add((equalityColumns.Take(options.MaxKeyColumns).Select(c => new IndexKeyColumn(c)).ToList(), CandidateOrigin.CompositeFilter));
        }

        if (equalityColumns.Count >= 1 && options.MaxKeyColumns >= 2)
        {
            foreach (string range in rangeColumns)
            {
                List<IndexKeyColumn> keys = equalityColumns.Take(options.MaxKeyColumns - 1).Select(c => new IndexKeyColumn(c)).ToList();
                keys.Add(new IndexKeyColumn(range));
                basics.Add((keys, CandidateOrigin.CompositeFilter));
            }
        }

        if (access.Order is { } order && order.Keys.All(k => table.HasColumn(k.Column)))
        {
            List<OrderKey> orderKeys = order.Keys.Take(options.MaxKeyColumns).ToList();
            var keys = equalityColumns
                .Where(c => !orderKeys.Exists(k => string.Equals(k.Column, c, StringComparison.Ordinal)))
                .Take(Math.Max(0, options.MaxKeyColumns - orderKeys.Count))
                .Select(c => new IndexKeyColumn(c))
                .ToList();
            keys.AddRange(orderKeys.Select(k => new IndexKeyColumn(k.Column, k.Direction)));
            basics.Add((keys, CandidateOrigin.OrderBy));

            // Order-only variant: with a LIMIT it may be cheaper to walk the index in order and filter.
            if (keys.Count > orderKeys.Count)
            {
                basics.Add((orderKeys.Select(k => new IndexKeyColumn(k.Column, k.Direction)).ToList(), CandidateOrigin.OrderBy));
            }
        }

        foreach (JoinOpportunity join in access.Joins.Where(j => table.HasColumn(j.Column)))
        {
            basics.Add((Keys(join.Column), CandidateOrigin.JoinLookup));
            string? companion = equalityColumns.FirstOrDefault(c => !string.Equals(c, join.Column, StringComparison.Ordinal));
            if (companion is not null && options.MaxKeyColumns >= 2)
            {
                basics.Add((new List<IndexKeyColumn> { new(join.Column), new(companion) }, CandidateOrigin.JoinLookup | CandidateOrigin.CompositeFilter));
            }
        }

        foreach ((List<IndexKeyColumn> keys, CandidateOrigin origin) in basics)
        {
            var candidate = new IndexCandidate(access.Relation, keys);
            yield return (candidate, origin);

            if (options.GenerateCoveringIndexes && access.RequiredColumns is { Count: > 0 } required && !candidate.Covers(required))
            {
                List<string> include = required
                    .Where(c => !candidate.ContainsColumn(c))
                    .OrderBy(c => c, StringComparer.Ordinal)
                    .ToList();
                if (include.Count <= options.MaxIncludeColumns && include.TrueForAll(table.HasColumn))
                {
                    yield return (new IndexCandidate(access.Relation, keys, include), origin | CandidateOrigin.Covering);
                }
            }
        }
    }

    private static List<IndexKeyColumn> Keys(string column) => new() { new IndexKeyColumn(column) };

    private static string? RedundancyReason(IndexCandidate candidate, TableStatistics table)
    {
        foreach (ExistingIndex existing in table.ExistingIndexes)
        {
            if (candidate.IsKeyPrefixOf(existing.KeyColumns)
                && candidate.IncludeColumns.All(c => existing.AllColumns.Contains(c, StringComparer.Ordinal))
                && candidate.KeyColumns.All(k => k.Direction == SortDirection.Ascending))
            {
                return $"Already served by existing index {existing.Name}.";
            }
        }

        return null;
    }
}
