using QueryMind.Domain.Indexing;

namespace QueryMind.Application.Parsing;

/// <summary>A parsed EXPLAIN <c>Sort Key</c> entry.</summary>
public sealed record ParsedSortKey(SqlExpression Expression, SortDirection Direction, bool? NullsFirst)
{
    /// <summary>The column when the key is a plain (possibly cast) column reference.</summary>
    public ColumnExpression? Column => Expression.StripCasts() as ColumnExpression;
}

/// <summary>Parses sort keys such as <c>o.created_at DESC NULLS LAST</c> or <c>(lower(name))</c>.</summary>
public static class SortKeyParser
{
    public static ParsedSortKey? TryParse(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        try
        {
            List<SqlToken> tokens = SqlTokenizer.Tokenize(key).ToList();
            SortDirection direction = SortDirection.Ascending;
            bool? nullsFirst = null;
            if (tokens.Count >= 2 && tokens[^2].IsKeyword("nulls"))
            {
                nullsFirst = tokens[^1].IsKeyword("first");
                tokens.RemoveRange(tokens.Count - 2, 2);
            }

            if (tokens.Count >= 1 && (tokens[^1].IsKeyword("desc") || tokens[^1].IsKeyword("asc")))
            {
                direction = tokens[^1].IsKeyword("desc") ? SortDirection.Descending : SortDirection.Ascending;
                tokens.RemoveAt(tokens.Count - 1);
            }

            // "USING <" style keys.
            if (tokens.Count >= 2 && tokens[^2].IsKeyword("using") && tokens[^1].Kind == SqlTokenKind.Operator)
            {
                direction = tokens[^1].Text == ">" ? SortDirection.Descending : SortDirection.Ascending;
                tokens.RemoveRange(tokens.Count - 2, 2);
            }

            if (tokens.Count == 0)
            {
                return null;
            }

            return new ParsedSortKey(ExpressionParser.Parse(tokens), direction, nullsFirst);
        }
        catch (SqlSyntaxException)
        {
            return null;
        }
    }
}
