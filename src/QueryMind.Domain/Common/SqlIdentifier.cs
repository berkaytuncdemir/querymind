using System.Text;

namespace QueryMind.Domain.Common;

/// <summary>PostgreSQL identifier quoting rules.</summary>
public static class SqlIdentifier
{
    private static readonly HashSet<string> ReservedKeywords = new(StringComparer.Ordinal)
    {
        "all", "analyse", "analyze", "and", "any", "array", "as", "asc", "asymmetric", "both", "case", "cast",
        "check", "collate", "column", "constraint", "create", "current_catalog", "current_date", "current_role",
        "current_time", "current_timestamp", "current_user", "default", "deferrable", "desc", "distinct", "do",
        "else", "end", "except", "false", "fetch", "for", "foreign", "from", "grant", "group", "having", "in",
        "initially", "intersect", "into", "lateral", "leading", "limit", "localtime", "localtimestamp", "not",
        "null", "offset", "on", "only", "or", "order", "placing", "primary", "references", "returning", "select",
        "session_user", "some", "symmetric", "system_user", "table", "then", "to", "trailing", "true", "union",
        "unique", "user", "using", "variadic", "when", "where", "window", "with",
    };

    /// <summary>Returns the identifier as PostgreSQL would need it written in SQL text.</summary>
    public static string Quote(string identifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        return NeedsQuoting(identifier)
            ? "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : identifier;
    }

    /// <summary>True when the identifier is not a plain lower-case, non-reserved name.</summary>
    public static bool NeedsQuoting(string identifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        char first = identifier[0];
        if (!(first is >= 'a' and <= 'z' || first == '_'))
        {
            return true;
        }

        foreach (char c in identifier)
        {
            if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c == '_' || c == '$'))
            {
                return true;
            }
        }

        return ReservedKeywords.Contains(identifier);
    }

    /// <summary>
    /// Splits a possibly qualified, possibly quoted name such as <c>public."Order Items"</c> into its parts.
    /// Unquoted parts are folded to lower case exactly like PostgreSQL does.
    /// </summary>
    public static IReadOnlyList<string> SplitQualifiedName(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool partWasQuoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
                partWasQuoted = true;
            }
            else if (c == '.')
            {
                parts.Add(Finish(current, partWasQuoted));
                current.Clear();
                partWasQuoted = false;
            }
            else if (!char.IsWhiteSpace(c))
            {
                current.Append(c);
            }
        }

        if (quoted)
        {
            throw new DomainException($"Unterminated quoted identifier in '{text}'.");
        }

        parts.Add(Finish(current, partWasQuoted));
        if (parts.Exists(string.IsNullOrEmpty))
        {
            throw new DomainException($"Invalid qualified name '{text}'.");
        }

        return parts;
    }

    private static string Finish(StringBuilder part, bool wasQuoted)
        => wasQuoted ? part.ToString() : part.ToString().ToLowerInvariant();
}
