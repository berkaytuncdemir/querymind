using System.Globalization;
using System.Text.RegularExpressions;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Explanations;

/// <summary>
/// Deterministic, pattern-based SQL rewrites for well-known anti-patterns. Every rewrite is a suggestion that
/// preserves semantics under the conditions stated in its rationale.
/// </summary>
public sealed partial class SqlRewriteAdvisor
{
    public const long KeysetPaginationOffsetThreshold = 1000;

    private const string Identifier = @"(?:""[^""]+""|[A-Za-z_][A-Za-z0-9_$]*)";
    private const string Qualified = Identifier + @"(?:\." + Identifier + ")?";

    public IReadOnlyList<QueryRewrite> Suggest(string sql, QueryPlan? plan = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        string trimmed = sql.Trim().TrimEnd(';').Trim();
        var rewrites = new List<QueryRewrite>();
        AddIfNotNull(rewrites, RewriteNotIn(trimmed));
        AddIfNotNull(rewrites, RewriteDateCast(trimmed));
        AddIfNotNull(rewrites, RewriteOffsetPagination(trimmed));
        AddIfNotNull(rewrites, RewriteSelectStar(trimmed, plan));
        rewrites.AddRange(SuggestExpressionIndexes(trimmed, plan));
        AddIfNotNull(rewrites, SuggestTrigramIndex(trimmed, plan));
        return rewrites;
    }

    /// <summary><c>x NOT IN (SELECT y FROM t …)</c> → <c>NOT EXISTS</c>: anti-join, and no surprise on NULLs.</summary>
    internal static QueryRewrite? RewriteNotIn(string sql)
    {
        Match match = NotInSubquery().Match(sql);
        if (!match.Success)
        {
            return null;
        }

        string outer = match.Groups["outer"].Value;
        string inner = match.Groups["inner"].Value;
        string table = match.Groups["table"].Value;
        string alias = match.Groups["alias"].Success ? match.Groups["alias"].Value : "sub";
        string where = match.Groups["where"].Success ? match.Groups["where"].Value.Trim() : string.Empty;
        string innerColumn = inner.Contains('.', StringComparison.Ordinal) ? inner : alias + "." + inner;
        string condition = innerColumn + " = " + outer + (where.Length > 0 ? " AND (" + where + ")" : string.Empty);
        string replacement = $"NOT EXISTS (SELECT 1 FROM {table} {alias} WHERE {condition})";
        return new QueryRewrite(
            "Replace NOT IN (subquery) with NOT EXISTS",
            sql[..match.Index] + replacement + sql[(match.Index + match.Length)..],
            "NOT IN over a subquery cannot be planned as a hashed anti-join when the subquery is large and returns no rows at all "
            + "as soon as the subquery yields a NULL. NOT EXISTS is planned as an Anti Join and has the intuitive NULL semantics "
            + "(the results are identical when the subquery column is NOT NULL).");
    }

    /// <summary><c>col::date = 'YYYY-MM-DD'</c> / <c>date(col) = …</c> → half-open range on the raw column (sargable).</summary>
    internal static QueryRewrite? RewriteDateCast(string sql)
    {
        Match match = DateCastEquality().Match(sql);
        if (!match.Success)
        {
            return null;
        }

        string column = match.Groups["cast"].Success ? match.Groups["cast"].Value : match.Groups["fn"].Value;
        string day = match.Groups["day"].Value;
        string replacement = $"{column} >= DATE '{day}' AND {column} < DATE '{day}' + 1";
        return new QueryRewrite(
            "Make the date predicate sargable",
            sql[..match.Index] + replacement + sql[(match.Index + match.Length)..],
            $"Casting {column} to date hides the column from B-tree indexes, so every row has to be evaluated. "
            + "A half-open range on the raw column selects the same day and can use an index on " + column + ".");
    }

    /// <summary>Large <c>OFFSET</c> → keyset pagination on the ORDER BY column.</summary>
    internal static QueryRewrite? RewriteOffsetPagination(string sql)
    {
        Match offset = OffsetClause().Match(sql);
        if (!offset.Success
            || !long.TryParse(offset.Groups["offset"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long rows)
            || rows < KeysetPaginationOffsetThreshold)
        {
            return null;
        }

        Match order = OrderByClause().Match(sql);
        if (!order.Success || order.Index > offset.Index)
        {
            return null;
        }

        string column = order.Groups["col"].Value;
        bool descending = order.Groups["dir"].Success && order.Groups["dir"].Value.Equals("DESC", StringComparison.OrdinalIgnoreCase);
        string comparison = $"{column} {(descending ? "<" : ">")} $1";
        string head = sql[..order.Index].TrimEnd();
        string connector = WhereKeyword().IsMatch(head) ? " AND " : " WHERE ";
        string tail = sql[order.Index..offset.Index].TrimEnd() + sql[(offset.Index + offset.Length)..];
        string rewritten = head + connector + comparison + " " + tail.Trim();
        return new QueryRewrite(
            "Use keyset pagination instead of OFFSET",
            rewritten,
            string.Format(
                CultureInfo.InvariantCulture,
                "OFFSET {0:N0} makes PostgreSQL produce and discard {0:N0} rows on every page. Passing the last seen {1} as $1 "
                + "lets an index on {1} start directly at the next page; cost no longer grows with the page number.",
                rows,
                column));
    }

    /// <summary><c>SELECT *</c> → explicit columns, taken from the VERBOSE plan output when available.</summary>
    internal static QueryRewrite? RewriteSelectStar(string sql, QueryPlan? plan)
    {
        Match match = SelectStar().Match(sql);
        if (!match.Success || plan?.Root.Output is not { Count: > 0 } output)
        {
            return null;
        }

        string columns = string.Join(", ", output);
        return new QueryRewrite(
            "List the needed columns instead of SELECT *",
            sql[..match.Groups["star"].Index] + columns + sql[(match.Groups["star"].Index + 1)..],
            "Selecting every column prevents index-only scans and widens sorts and hash tables. Keep only the columns the "
            + "caller reads; a covering index (INCLUDE) can then answer the query without touching the heap.");
    }

    /// <summary><c>lower(col) = …</c> style predicates → expression index on the scanned relation.</summary>
    internal static IEnumerable<QueryRewrite> SuggestExpressionIndexes(string sql, QueryPlan? plan)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in FunctionPredicate().Matches(sql))
        {
            string function = match.Groups["fn"].Value.ToLowerInvariant();
            string column = match.Groups["col"].Value;
            string bareColumn = column.Contains('.', StringComparison.Ordinal) ? column[(column.LastIndexOf('.') + 1)..] : column;
            string? table = ResolveTable(plan, bareColumn) ?? SingleFromTable(sql);
            if (table is null || !seen.Add(function + "(" + bareColumn + ")"))
            {
                continue;
            }

            yield return new QueryRewrite(
                $"Create an expression index on {function}({bareColumn})",
                $"CREATE INDEX CONCURRENTLY ON {table} ({function}({bareColumn}))",
                $"The predicate compares {function}({bareColumn}); a plain index on {bareColumn} cannot serve it, an expression index "
                + "on exactly the same expression can (run ANALYZE afterwards so the planner gets statistics for the expression).",
                IsDdl: true);
        }
    }

    /// <summary><c>LIKE '%…'</c> → pg_trgm GIN index.</summary>
    internal static QueryRewrite? SuggestTrigramIndex(string sql, QueryPlan? plan)
    {
        Match match = LeadingWildcardLike().Match(sql);
        if (!match.Success)
        {
            return null;
        }

        string column = match.Groups["col"].Value;
        string bareColumn = column.Contains('.', StringComparison.Ordinal) ? column[(column.LastIndexOf('.') + 1)..] : column;
        string? table = ResolveTable(plan, bareColumn) ?? SingleFromTable(sql);
        if (table is null)
        {
            return null;
        }

        return new QueryRewrite(
            $"Create a trigram index for the leading-wildcard search on {bareColumn}",
            $"CREATE EXTENSION IF NOT EXISTS pg_trgm;\nCREATE INDEX CONCURRENTLY ON {table} USING gin ({bareColumn} gin_trgm_ops)",
            "A pattern that starts with % cannot use a B-tree. A GIN index with gin_trgm_ops supports LIKE/ILIKE with leading wildcards.",
            IsDdl: true);
    }

    private static string? ResolveTable(QueryPlan? plan, string column)
    {
        PlanNode? scan = plan?.Nodes.FirstOrDefault(n =>
            n.Relation is not null
            && n.Kind.IsRelationScan()
            && n.Filter is not null
            && n.Filter.Contains(column, StringComparison.Ordinal));
        return scan?.Relation?.QualifiedName;
    }

    private static string? SingleFromTable(string sql)
    {
        Match match = SingleFrom().Match(sql);
        return match.Success ? match.Groups["table"].Value : null;
    }

    private static void AddIfNotNull(List<QueryRewrite> rewrites, QueryRewrite? rewrite)
    {
        if (rewrite is not null)
        {
            rewrites.Add(rewrite);
        }
    }

    [GeneratedRegex(@"(?<outer>" + Qualified + @")\s+NOT\s+IN\s*\(\s*SELECT\s+(?:DISTINCT\s+)?(?<inner>" + Qualified + @")\s+FROM\s+(?<table>" + Qualified + @")(?:\s+(?:AS\s+)?(?!WHERE\b)(?<alias>" + Identifier + @"))?(?:\s+WHERE\s+(?<where>[^()]*?))?\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NotInSubquery();

    [GeneratedRegex(@"(?:(?<cast>" + Qualified + @")\s*::\s*date|\bdate\s*\(\s*(?<fn>" + Qualified + @")\s*\))\s*=\s*(?:DATE\s+)?'(?<day>\d{4}-\d{2}-\d{2})'(?:\s*::\s*date)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DateCastEquality();

    [GeneratedRegex(@"\s+OFFSET\s+(?<offset>\d+)(?:\s+ROWS?)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OffsetClause();

    [GeneratedRegex(@"\bORDER\s+BY\s+(?<col>" + Qualified + @")(?:\s+(?<dir>ASC|DESC))?(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.RightToLeft, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OrderByClause();

    [GeneratedRegex(@"\bWHERE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex WhereKeyword();

    [GeneratedRegex(@"^\s*SELECT\s+(?:DISTINCT\s+)?(?<star>\*)\s+FROM\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SelectStar();

    [GeneratedRegex(@"\b(?<fn>lower|upper|btrim|trim)\s*\(\s*(?<col>" + Qualified + @")\s*\)\s*(?:=|LIKE\b|IN\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FunctionPredicate();

    [GeneratedRegex(@"(?<col>" + Qualified + @")\s+I?LIKE\s+'%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LeadingWildcardLike();

    [GeneratedRegex(@"\bFROM\s+(?<table>" + Qualified + @")(?:\s+(?:AS\s+)?" + Identifier + @")?\s*(?:WHERE|ORDER|GROUP|LIMIT|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SingleFrom();
}
