using System.Text;

namespace QueryMind.Application.Parsing;

/// <summary>
/// Tokenizer for PostgreSQL SQL and the expression text printed by EXPLAIN (Filter, Index Cond, Sort Key...).
/// Handles quoted identifiers, standard / E'' / dollar-quoted strings, comments, positional parameters and casts.
/// </summary>
public static class SqlTokenizer
{
    private const string OperatorChars = "+-*/<>=~!@#%^&|`?";

    public static IReadOnlyList<SqlToken> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new List<SqlToken>();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && Peek(text, i + 1) == '-')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && Peek(text, i + 1) == '*')
            {
                i = SkipBlockComment(text, i);
            }
            else if (c == '\'' || ((c is 'E' or 'e') && Peek(text, i + 1) == '\''))
            {
                int start = i;
                bool escapes = c != '\'';
                if (escapes)
                {
                    i++;
                }

                string value = ReadString(text, ref i, escapes);
                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, value, start));
            }
            else if (c == '$' && TryReadDollarQuoted(text, ref i, out SqlToken dollarString))
            {
                tokens.Add(dollarString);
            }
            else if (c == '$' && char.IsDigit(Peek(text, i + 1)))
            {
                int start = i++;
                while (i < text.Length && char.IsDigit(text[i]))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Parameter, text[start..i], start));
            }
            else if (c == '"')
            {
                int start = i;
                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, ReadQuotedIdentifier(text, ref i), start));
            }
            else if (char.IsDigit(c) || (c == '.' && char.IsDigit(Peek(text, i + 1))))
            {
                int start = i;
                i = ReadNumber(text, i);
                tokens.Add(new SqlToken(SqlTokenKind.Number, text[start..i], start));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '$'))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Identifier, text[start..i], start));
            }
            else if (c == ':' && Peek(text, i + 1) == ':')
            {
                tokens.Add(new SqlToken(SqlTokenKind.Cast, "::", i));
                i += 2;
            }
            else
            {
                SqlTokenKind? single = c switch
                {
                    '(' => SqlTokenKind.LeftParen,
                    ')' => SqlTokenKind.RightParen,
                    '[' => SqlTokenKind.LeftBracket,
                    ']' => SqlTokenKind.RightBracket,
                    ',' => SqlTokenKind.Comma,
                    '.' => SqlTokenKind.Dot,
                    ';' => SqlTokenKind.Semicolon,
                    _ => null,
                };
                if (single is SqlTokenKind kind)
                {
                    tokens.Add(new SqlToken(kind, c.ToString(), i));
                    i++;
                }
                else if (OperatorChars.Contains(c, StringComparison.Ordinal) || c == ':')
                {
                    int start = i;
                    while (i < text.Length && (OperatorChars.Contains(text[i], StringComparison.Ordinal) || (text[i] == ':' && Peek(text, i + 1) != ':')))
                    {
                        if (text[i] == '-' && Peek(text, i + 1) == '-' && i > start)
                        {
                            break;
                        }

                        i++;
                    }

                    tokens.Add(new SqlToken(SqlTokenKind.Operator, text[start..i], start));
                }
                else
                {
                    throw new SqlSyntaxException($"Unexpected character '{c}' at position {i}.");
                }
            }
        }

        return tokens;
    }

    private static char Peek(string text, int index) => index < text.Length ? text[index] : '\0';

    private static int SkipBlockComment(string text, int i)
    {
        int depth = 0;
        while (i < text.Length)
        {
            if (text[i] == '/' && Peek(text, i + 1) == '*')
            {
                depth++;
                i += 2;
            }
            else if (text[i] == '*' && Peek(text, i + 1) == '/')
            {
                depth--;
                i += 2;
                if (depth == 0)
                {
                    return i;
                }
            }
            else
            {
                i++;
            }
        }

        throw new SqlSyntaxException("Unterminated block comment.");
    }

    private static string ReadString(string text, ref int i, bool backslashEscapes)
    {
        var value = new StringBuilder();
        i++; // opening quote
        while (i < text.Length)
        {
            char c = text[i];
            if (backslashEscapes && c == '\\' && i + 1 < text.Length)
            {
                value.Append(text[i + 1]);
                i += 2;
            }
            else if (c == '\'')
            {
                if (Peek(text, i + 1) == '\'')
                {
                    value.Append('\'');
                    i += 2;
                }
                else
                {
                    i++;
                    return value.ToString();
                }
            }
            else
            {
                value.Append(c);
                i++;
            }
        }

        throw new SqlSyntaxException("Unterminated string literal.");
    }

    private static bool TryReadDollarQuoted(string text, ref int i, out SqlToken token)
    {
        int tagEnd = i + 1;
        while (tagEnd < text.Length && (char.IsLetterOrDigit(text[tagEnd]) || text[tagEnd] == '_'))
        {
            tagEnd++;
        }

        if (tagEnd >= text.Length || text[tagEnd] != '$' || (tagEnd > i + 1 && char.IsDigit(text[i + 1])))
        {
            token = default;
            return false;
        }

        string tag = text[i..(tagEnd + 1)];
        int close = text.IndexOf(tag, tagEnd + 1, StringComparison.Ordinal);
        if (close < 0)
        {
            throw new SqlSyntaxException("Unterminated dollar-quoted string.");
        }

        token = new SqlToken(SqlTokenKind.StringLiteral, text[(tagEnd + 1)..close], i);
        i = close + tag.Length;
        return true;
    }

    private static string ReadQuotedIdentifier(string text, ref int i)
    {
        var value = new StringBuilder();
        i++;
        while (i < text.Length)
        {
            if (text[i] == '"')
            {
                if (Peek(text, i + 1) == '"')
                {
                    value.Append('"');
                    i += 2;
                    continue;
                }

                i++;
                return value.ToString();
            }

            value.Append(text[i++]);
        }

        throw new SqlSyntaxException("Unterminated quoted identifier.");
    }

    private static int ReadNumber(string text, int i)
    {
        while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.'))
        {
            i++;
        }

        if (i < text.Length && text[i] is 'e' or 'E' && (char.IsDigit(Peek(text, i + 1)) || (Peek(text, i + 1) is '+' or '-' && char.IsDigit(Peek(text, i + 2)))))
        {
            i += 2;
            while (i < text.Length && char.IsDigit(text[i]))
            {
                i++;
            }
        }

        return i;
    }
}
