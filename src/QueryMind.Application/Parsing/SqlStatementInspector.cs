using QueryMind.Domain.Common;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Parsing;

/// <summary>Statement level facts derived from SQL text.</summary>
public sealed record StatementInfo(StatementKind Kind, RelationName? TargetRelation, IReadOnlyList<string>? UpdatedColumns);

/// <summary>
/// Lightweight SQL inspection: statement kind (looking through WITH clauses), write target and the columns
/// assigned by UPDATE ... SET, which decide whether an UPDATE can stay HOT.
/// </summary>
public sealed class SqlStatementInspector
{
    private static readonly HashSet<string> SetClauseTerminators = new(StringComparer.OrdinalIgnoreCase) { "from", "where", "returning" };

    public StatementInfo Inspect(string sql)
    {
        ArgumentException.ThrowIfNullOrEmpty(sql);
        IReadOnlyList<SqlToken> tokens = SqlTokenizer.Tokenize(sql);
        int index = FindMainStatement(tokens);
        SqlToken keyword = tokens[index];
        string verb = keyword.Text.ToLowerInvariant();
        return verb switch
        {
            "select" or "values" or "table" => new StatementInfo(StatementKind.Select, null, null),
            "insert" => new StatementInfo(StatementKind.Insert, ParseTarget(tokens, Skip(tokens, index + 1, "into")), null),
            "delete" => new StatementInfo(StatementKind.Delete, ParseTarget(tokens, Skip(tokens, index + 1, "from")), null),
            "update" => ParseUpdate(tokens, index + 1),
            _ => throw new SqlSyntaxException($"Unsupported statement '{keyword.Text}'. Only SELECT, INSERT, UPDATE and DELETE are analysed."),
        };
    }

    private static int FindMainStatement(IReadOnlyList<SqlToken> tokens)
    {
        int depth = 0;
        bool inWith = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            SqlToken token = tokens[i];
            if (token.Kind == SqlTokenKind.LeftParen)
            {
                depth++;
                continue;
            }

            if (token.Kind == SqlTokenKind.RightParen)
            {
                depth--;
                continue;
            }

            if (token.Kind != SqlTokenKind.Identifier || (depth > 0 && !(depth == 1 && !inWith && IsLeadingParen(tokens, i))))
            {
                continue;
            }

            if (token.IsKeyword("with"))
            {
                inWith = true;
                continue;
            }

            if (token.IsKeyword("select") || token.IsKeyword("insert") || token.IsKeyword("update")
                || token.IsKeyword("delete") || token.IsKeyword("values") || token.IsKeyword("table") || token.IsKeyword("merge"))
            {
                return i;
            }

            if (!inWith && depth == 0)
            {
                throw new SqlSyntaxException($"Unsupported statement '{token.Text}'.");
            }
        }

        throw new SqlSyntaxException("No SELECT, INSERT, UPDATE or DELETE statement found.");
    }

    private static bool IsLeadingParen(IReadOnlyList<SqlToken> tokens, int index)
        => index > 0 && tokens[index - 1].Kind == SqlTokenKind.LeftParen && tokens.Take(index - 1).All(t => t.Kind == SqlTokenKind.LeftParen);

    private static int Skip(IReadOnlyList<SqlToken> tokens, int index, string keyword)
    {
        if (index < tokens.Count && tokens[index].IsKeyword(keyword))
        {
            return index + 1;
        }

        throw new SqlSyntaxException($"Expected {keyword.ToUpperInvariant()}.");
    }

    private static RelationName ParseTarget(IReadOnlyList<SqlToken> tokens, int index)
    {
        if (index < tokens.Count && tokens[index].IsKeyword("only"))
        {
            index++;
        }

        var parts = new List<string>();
        while (index < tokens.Count && tokens[index].IsIdentifierLike)
        {
            parts.Add(tokens[index].IdentifierValue);
            index++;
            if (index < tokens.Count && tokens[index].Kind == SqlTokenKind.Dot)
            {
                index++;
            }
            else
            {
                break;
            }
        }

        return parts.Count switch
        {
            1 => new RelationName(RelationName.DefaultSchema, parts[0]),
            2 => new RelationName(parts[0], parts[1]),
            3 => new RelationName(parts[1], parts[2]),
            _ => throw new SqlSyntaxException("Expected a table name."),
        };
    }

    private static StatementInfo ParseUpdate(IReadOnlyList<SqlToken> tokens, int index)
    {
        RelationName target = ParseTarget(tokens, index);
        int set = -1;
        for (int i = index; i < tokens.Count; i++)
        {
            if (tokens[i].IsKeyword("set"))
            {
                set = i;
                break;
            }
        }

        if (set < 0)
        {
            throw new SqlSyntaxException("UPDATE without SET.");
        }

        var columns = new List<string>();
        int depth = 0;
        bool expectTarget = true;
        for (int i = set + 1; i < tokens.Count; i++)
        {
            SqlToken token = tokens[i];
            if (depth == 0 && token.Kind == SqlTokenKind.Identifier && SetClauseTerminators.Contains(token.Text))
            {
                break;
            }

            if (token.Kind == SqlTokenKind.Semicolon)
            {
                break;
            }

            if (expectTarget)
            {
                if (token.Kind == SqlTokenKind.LeftParen)
                {
                    // (a, b) = (...)
                    i++;
                    while (i < tokens.Count && tokens[i].Kind != SqlTokenKind.RightParen)
                    {
                        if (tokens[i].IsIdentifierLike)
                        {
                            columns.Add(tokens[i].IdentifierValue);
                        }

                        i++;
                    }
                }
                else if (token.IsIdentifierLike)
                {
                    columns.Add(token.IdentifierValue);
                }

                expectTarget = false;
                continue;
            }

            if (token.Kind == SqlTokenKind.LeftParen || token.Kind == SqlTokenKind.LeftBracket)
            {
                depth++;
            }
            else if (token.Kind == SqlTokenKind.RightParen || token.Kind == SqlTokenKind.RightBracket)
            {
                depth--;
            }
            else if (token.Kind == SqlTokenKind.Comma && depth == 0)
            {
                expectTarget = true;
            }
        }

        if (columns.Count == 0)
        {
            throw new SqlSyntaxException("UPDATE ... SET without assigned columns.");
        }

        return new StatementInfo(StatementKind.Update, target, columns.Distinct(StringComparer.Ordinal).ToList());
    }
}
