using System.Globalization;

namespace QueryMind.Application.Parsing;

/// <summary>
/// Recursive-descent parser for scalar/boolean expressions as printed by EXPLAIN and as written in WHERE clauses.
/// Unknown constructs degrade to <see cref="OpaqueExpression"/> instead of failing, so that one exotic
/// operator never hides the analysable predicates around it.
/// </summary>
public sealed class ExpressionParser
{
    private static readonly HashSet<string> ComparisonOperators = new(StringComparer.Ordinal)
    {
        "=", "<>", "!=", "<", ">", "<=", ">=", "~~", "!~~", "~~*", "!~~*", "~", "~*", "!~", "!~*",
        "@>", "<@", "&&", "@@", "?", "?|", "?&", "<->", "-|-", "&<", "&>", "<<", ">>",
    };

    private static readonly HashSet<string> ValueKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "true", "false", "current_date", "current_time", "current_timestamp", "localtime",
        "localtimestamp", "current_user", "session_user", "current_role", "current_schema", "current_catalog", "user",
    };

    private static readonly HashSet<string> TypeContinuationWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "without", "with", "time", "zone", "varying", "precision",
    };

    private static readonly HashSet<string> SubPlanWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SubPlan", "InitPlan", "hashed", "CTE",
    };

    private readonly IReadOnlyList<SqlToken> _tokens;
    private int _position;

    private ExpressionParser(IReadOnlyList<SqlToken> tokens)
    {
        _tokens = tokens;
    }

    /// <summary>Parses an expression, throwing <see cref="SqlSyntaxException"/> on malformed input.</summary>
    public static SqlExpression Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        IReadOnlyList<SqlToken> tokens = SqlTokenizer.Tokenize(text);
        if (tokens.Count == 0)
        {
            throw new SqlSyntaxException("Empty expression.");
        }

        return Parse(tokens);
    }

    public static SqlExpression Parse(IReadOnlyList<SqlToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var parser = new ExpressionParser(tokens);
        SqlExpression expression = parser.ParseOr();
        if (parser._position < tokens.Count)
        {
            throw new SqlSyntaxException($"Unexpected token '{tokens[parser._position].Text}' at position {tokens[parser._position].Position}.");
        }

        return expression;
    }

    /// <summary>Parses an expression; returns null instead of throwing for malformed input.</summary>
    public static SqlExpression? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return Parse(text);
        }
        catch (SqlSyntaxException)
        {
            return null;
        }
    }

    private SqlToken? Current => _position < _tokens.Count ? _tokens[_position] : null;

    private SqlToken? PeekToken(int offset) => _position + offset < _tokens.Count ? _tokens[_position + offset] : null;

    private SqlExpression ParseOr()
    {
        SqlExpression first = ParseAnd();
        if (!IsKeyword("or"))
        {
            return first;
        }

        var operands = new List<SqlExpression> { first };
        while (IsKeyword("or"))
        {
            _position++;
            operands.Add(ParseAnd());
        }

        return new LogicalExpression(LogicalOperator.Or, operands);
    }

    private SqlExpression ParseAnd()
    {
        SqlExpression first = ParseNot();
        if (!IsKeyword("and"))
        {
            return first;
        }

        var operands = new List<SqlExpression> { first };
        while (IsKeyword("and"))
        {
            _position++;
            operands.Add(ParseNot());
        }

        return new LogicalExpression(LogicalOperator.And, operands);
    }

    private SqlExpression ParseNot()
    {
        if (IsKeyword("not"))
        {
            _position++;
            return new NotExpression(ParseNot());
        }

        return ParsePredicate();
    }

    private SqlExpression ParsePredicate()
    {
        SqlExpression left = ParseAdditive();
        while (true)
        {
            if (IsKeyword("is"))
            {
                left = ParseIsTest(left);
                continue;
            }

            bool negated = false;
            if (IsKeyword("not") && PeekToken(1) is { } next && (next.IsKeyword("like") || next.IsKeyword("ilike") || next.IsKeyword("in") || next.IsKeyword("between")))
            {
                negated = true;
                _position++;
            }

            if (IsKeyword("like") || IsKeyword("ilike"))
            {
                bool caseInsensitive = IsKeyword("ilike");
                _position++;
                SqlExpression pattern = ParseAdditive();
                if (IsKeyword("escape"))
                {
                    _position++;
                    ParseAdditive();
                }

                string op = (negated ? "!" : string.Empty) + (caseInsensitive ? "~~*" : "~~");
                left = new BinaryExpression(left, op, pattern);
                continue;
            }

            if (IsKeyword("in"))
            {
                _position++;
                left = ParseInList(left, negated);
                continue;
            }

            if (IsKeyword("between"))
            {
                _position++;
                if (IsKeyword("symmetric"))
                {
                    _position++;
                }

                SqlExpression low = ParseAdditive();
                ExpectKeyword("and");
                SqlExpression high = ParseAdditive();
                SqlExpression range = new LogicalExpression(
                    LogicalOperator.And,
                    new SqlExpression[] { new BinaryExpression(left, ">=", low), new BinaryExpression(left, "<=", high) });
                left = negated ? new NotExpression(range) : range;
                continue;
            }

            if (negated)
            {
                throw new SqlSyntaxException("NOT must be followed by LIKE, ILIKE, IN or BETWEEN here.");
            }

            if (Current is { Kind: SqlTokenKind.Operator } opToken && ComparisonOperators.Contains(opToken.Text))
            {
                _position++;
                if (IsKeyword("any") || IsKeyword("some") || IsKeyword("all"))
                {
                    string quantifier = Current!.Value.Text.ToUpperInvariant();
                    _position++;
                    Expect(SqlTokenKind.LeftParen);
                    SqlExpression inner = IsKeyword("select") ? ParseSubquery() : ParseOr();
                    Expect(SqlTokenKind.RightParen);
                    left = new QuantifiedExpression(left, opToken.Text, quantifier == "SOME" ? "ANY" : quantifier, inner);
                }
                else
                {
                    left = new BinaryExpression(left, opToken.Text, ParseAdditive());
                }

                continue;
            }

            return left;
        }
    }

    private SqlExpression ParseIsTest(SqlExpression operand)
    {
        _position++; // IS
        bool negated = false;
        if (IsKeyword("not"))
        {
            negated = true;
            _position++;
        }

        if (IsKeyword("null"))
        {
            _position++;
            return new NullTestExpression(operand, negated);
        }

        if (IsKeyword("true") || IsKeyword("false") || IsKeyword("unknown"))
        {
            string value = Current!.Value.Text.ToUpperInvariant();
            _position++;
            return new OpaqueExpression("IS " + (negated ? "NOT " : string.Empty) + value, new[] { operand });
        }

        if (IsKeyword("distinct"))
        {
            _position++;
            ExpectKeyword("from");
            SqlExpression other = ParseAdditive();
            return new BinaryExpression(operand, negated ? "IS NOT DISTINCT FROM" : "IS DISTINCT FROM", other);
        }

        throw new SqlSyntaxException("Unsupported IS test.");
    }

    private QuantifiedExpression ParseInList(SqlExpression left, bool negated)
    {
        Expect(SqlTokenKind.LeftParen);
        SqlExpression list;
        if (IsKeyword("select"))
        {
            list = ParseSubquery();
        }
        else
        {
            var items = new List<SqlExpression> { ParseOr() };
            while (Current?.Kind == SqlTokenKind.Comma)
            {
                _position++;
                items.Add(ParseOr());
            }

            list = new ArrayExpression(items.Count, items);
        }

        Expect(SqlTokenKind.RightParen);
        return negated
            ? new QuantifiedExpression(left, "<>", "ALL", list)
            : new QuantifiedExpression(left, "=", "ANY", list);
    }

    private SqlExpression ParseAdditive()
    {
        SqlExpression left = ParseUnary();
        while (Current is { Kind: SqlTokenKind.Operator } token && !ComparisonOperators.Contains(token.Text))
        {
            _position++;
            SqlExpression right = ParseUnary();
            left = new BinaryExpression(left, token.Text, right);
        }

        return left;
    }

    private SqlExpression ParseUnary()
    {
        if (Current is { Kind: SqlTokenKind.Operator } token && token.Text is "-" or "+" or "~" or "@" or "|/")
        {
            _position++;
            SqlExpression operand = ParseUnary();
            return operand is ConstantExpression constant
                ? new ConstantExpression(token.Text + constant.Text)
                : new OpaqueExpression("unary " + token.Text, new[] { operand });
        }

        return ParsePostfix(ParsePrimary());
    }

    private SqlExpression ParsePostfix(SqlExpression expression)
    {
        while (true)
        {
            if (Current?.Kind == SqlTokenKind.Cast)
            {
                _position++;
                string typeName = ParseTypeName();
                expression = expression is ConstantExpression { Text: var text } && typeName.EndsWith("[]", StringComparison.Ordinal)
                    ? new ArrayExpression(CountArrayLiteralElements(text), Array.Empty<SqlExpression>())
                    : new CastExpression(expression, typeName);
                continue;
            }

            if (Current?.Kind == SqlTokenKind.LeftBracket)
            {
                _position++;
                var children = new List<SqlExpression> { expression };
                while (Current is { } token && token.Kind != SqlTokenKind.RightBracket)
                {
                    if (token.Kind == SqlTokenKind.Operator && token.Text == ":")
                    {
                        _position++;
                        continue;
                    }

                    children.Add(ParseAdditive());
                }

                Expect(SqlTokenKind.RightBracket);
                expression = new OpaqueExpression("subscript", children);
                continue;
            }

            if (IsKeyword("collate"))
            {
                _position++;
                ParseQualifiedName();
                continue;
            }

            return expression;
        }
    }

    private SqlExpression ParsePrimary()
    {
        SqlToken token = Current ?? throw new SqlSyntaxException("Unexpected end of expression.");
        switch (token.Kind)
        {
            case SqlTokenKind.LeftParen:
                _position++;
                if (IsKeyword("select") || IsKeyword("with") || IsKeyword("values"))
                {
                    SqlExpression subquery = ParseSubquery();
                    Expect(SqlTokenKind.RightParen);
                    return subquery;
                }

                SqlExpression first = ParseOr();
                if (Current?.Kind == SqlTokenKind.Comma)
                {
                    var row = new List<SqlExpression> { first };
                    while (Current?.Kind == SqlTokenKind.Comma)
                    {
                        _position++;
                        row.Add(ParseOr());
                    }

                    Expect(SqlTokenKind.RightParen);
                    return new FunctionExpression("row", row);
                }

                Expect(SqlTokenKind.RightParen);
                return first;
            case SqlTokenKind.StringLiteral:
                _position++;
                return new ConstantExpression("'" + token.Text + "'");
            case SqlTokenKind.Number:
            case SqlTokenKind.Parameter:
                _position++;
                return new ConstantExpression(token.Text);
            case SqlTokenKind.Identifier:
                return ParseIdentifierPrimary(token);
            case SqlTokenKind.QuotedIdentifier:
                return ParseNameOrCall();
            default:
                throw new SqlSyntaxException($"Unexpected token '{token.Text}' at position {token.Position}.");
        }
    }

    private SqlExpression ParseIdentifierPrimary(SqlToken token)
    {
        if (ValueKeywords.Contains(token.Text) && PeekToken(1)?.Kind != SqlTokenKind.LeftParen && PeekToken(1)?.Kind != SqlTokenKind.Dot)
        {
            _position++;
            return new ConstantExpression(token.Text.ToUpperInvariant());
        }

        if (token.IsKeyword("case"))
        {
            return ParseCase();
        }

        if (token.IsKeyword("array") && PeekToken(1)?.Kind == SqlTokenKind.LeftBracket)
        {
            _position += 2;
            var elements = new List<SqlExpression>();
            if (Current?.Kind != SqlTokenKind.RightBracket)
            {
                elements.Add(ParseOr());
                while (Current?.Kind == SqlTokenKind.Comma)
                {
                    _position++;
                    elements.Add(ParseOr());
                }
            }

            Expect(SqlTokenKind.RightBracket);
            return new ArrayExpression(elements.Count, elements);
        }

        if (token.IsKeyword("exists") && PeekToken(1)?.Kind == SqlTokenKind.LeftParen)
        {
            _position += 2;
            SqlExpression subquery = ParseSubquery();
            Expect(SqlTokenKind.RightParen);
            return new OpaqueExpression("EXISTS", new[] { subquery });
        }

        if (SubPlanWords.Contains(token.Text) && PeekToken(1) is { } next && (next.Kind == SqlTokenKind.Number || next.IsKeyword("SubPlan") || next.IsKeyword("InitPlan")))
        {
            var description = new List<string>();
            while (Current is { } part && (part.Kind == SqlTokenKind.Number || SubPlanWords.Contains(part.Text)))
            {
                description.Add(part.Text);
                _position++;
            }

            SqlExpression subPlan = new OpaqueExpression(string.Join(' ', description), Array.Empty<SqlExpression>());
            if (Current?.Kind == SqlTokenKind.Dot && PeekToken(1)?.IsIdentifierLike == true)
            {
                _position += 2;
            }

            return subPlan;
        }

        // Typed literal: date '2024-01-01', interval '1 day', timestamp with time zone '...'.
        int lookahead = 1;
        while (PeekToken(lookahead) is { Kind: SqlTokenKind.Identifier } word && TypeContinuationWords.Contains(word.Text))
        {
            lookahead++;
        }

        if (PeekToken(lookahead)?.Kind == SqlTokenKind.StringLiteral)
        {
            _position += lookahead;
            string literal = Current!.Value.Text;
            _position++;
            return new ConstantExpression(token.Text.ToLowerInvariant() + " '" + literal + "'");
        }

        return ParseNameOrCall();
    }

    private SqlExpression ParseNameOrCall()
    {
        List<string> parts = ParseQualifiedName();
        if (Current?.Kind == SqlTokenKind.LeftParen)
        {
            _position++;
            var arguments = new List<SqlExpression>();
            if (IsKeyword("distinct") || IsKeyword("all"))
            {
                _position++;
            }

            if (Current is { Kind: SqlTokenKind.Operator, Text: "*" })
            {
                _position++;
            }
            else if (Current?.Kind != SqlTokenKind.RightParen)
            {
                arguments.Add(ParseFunctionArgument());
                while (Current?.Kind == SqlTokenKind.Comma)
                {
                    _position++;
                    arguments.Add(ParseFunctionArgument());
                }
            }

            Expect(SqlTokenKind.RightParen);
            string name = string.Join('.', parts);
            if (IsKeyword("filter") || IsKeyword("over"))
            {
                throw new SqlSyntaxException("Aggregate/window function calls are not supported in predicates.");
            }

            return new FunctionExpression(name, arguments);
        }

        return parts.Count switch
        {
            1 => new ColumnExpression(null, parts[0]),
            _ => new ColumnExpression(parts[^2], parts[^1]),
        };
    }

    private SqlExpression ParseFunctionArgument()
    {
        // Named notation: f(a => 1). Also tolerate ORDER BY inside aggregates by stopping at it.
        if (Current?.IsIdentifierLike == true && PeekToken(1) is { Kind: SqlTokenKind.Operator, Text: "=>" })
        {
            _position += 2;
        }

        SqlExpression argument = ParseOr();

        // Keywords that appear inside special function syntax: extract(year FROM x), substring(x FROM 1 FOR 2), trim(both ' ' FROM x).
        var extra = new List<SqlExpression> { argument };
        while (IsKeyword("from") || IsKeyword("for") || IsKeyword("in") || IsKeyword("placing"))
        {
            _position++;
            extra.Add(ParseOr());
        }

        return extra.Count == 1 ? argument : new OpaqueExpression("special-function-arguments", extra);
    }

    private OpaqueExpression ParseCase()
    {
        _position++; // CASE
        var children = new List<SqlExpression>();
        if (!IsKeyword("when"))
        {
            children.Add(ParseOr());
        }

        while (IsKeyword("when"))
        {
            _position++;
            children.Add(ParseOr());
            ExpectKeyword("then");
            children.Add(ParseOr());
        }

        if (IsKeyword("else"))
        {
            _position++;
            children.Add(ParseOr());
        }

        ExpectKeyword("end");
        return new OpaqueExpression("CASE", children);
    }

    /// <summary>Skips a parenthesised sub-select (the caller consumes the closing parenthesis).</summary>
    private OpaqueExpression ParseSubquery()
    {
        int depth = 0;
        while (Current is { } token)
        {
            if (token.Kind == SqlTokenKind.LeftParen)
            {
                depth++;
            }
            else if (token.Kind == SqlTokenKind.RightParen)
            {
                if (depth == 0)
                {
                    return new OpaqueExpression("subquery", Array.Empty<SqlExpression>());
                }

                depth--;
            }

            _position++;
        }

        throw new SqlSyntaxException("Unterminated subquery.");
    }

    private List<string> ParseQualifiedName()
    {
        var parts = new List<string> { ExpectIdentifier() };
        while (Current?.Kind == SqlTokenKind.Dot)
        {
            _position++;
            if (Current is { Kind: SqlTokenKind.Operator, Text: "*" })
            {
                _position++;
                parts.Add("*");
                break;
            }

            parts.Add(ExpectIdentifier());
        }

        return parts;
    }

    private string ParseTypeName()
    {
        List<string> parts = ParseQualifiedName();
        string name = string.Join('.', parts);
        while (Current is { Kind: SqlTokenKind.Identifier } word && TypeContinuationWords.Contains(word.Text))
        {
            name += " " + word.Text.ToLowerInvariant();
            _position++;
        }

        if (Current?.Kind == SqlTokenKind.LeftParen)
        {
            _position++;
            var modifiers = new List<string>();
            while (Current is { } token && token.Kind != SqlTokenKind.RightParen)
            {
                if (token.Kind != SqlTokenKind.Comma)
                {
                    modifiers.Add(token.Text);
                }

                _position++;
            }

            Expect(SqlTokenKind.RightParen);
            name += "(" + string.Join(',', modifiers) + ")";
        }

        while (Current?.Kind == SqlTokenKind.LeftBracket && PeekToken(1)?.Kind == SqlTokenKind.RightBracket)
        {
            _position += 2;
            name += "[]";
        }

        return name;
    }

    private static int? CountArrayLiteralElements(string literal)
    {
        // literal is the quoted constant text: '{a,b,"c,d"}'
        string body = literal.Trim('\'').Trim();
        if (body.Length < 2 || body[0] != '{' || body[^1] != '}')
        {
            return null;
        }

        body = body[1..^1];
        if (body.Trim().Length == 0)
        {
            return 0;
        }

        int count = 1;
        int depth = 0;
        bool quoted = false;
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (quoted)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                count++;
            }
        }

        return count;
    }

    private bool IsKeyword(string keyword) => Current is { } token && token.IsKeyword(keyword);

    private void ExpectKeyword(string keyword)
    {
        if (!IsKeyword(keyword))
        {
            throw new SqlSyntaxException(string.Format(CultureInfo.InvariantCulture, "Expected '{0}' at token {1}.", keyword.ToUpperInvariant(), _position));
        }

        _position++;
    }

    private void Expect(SqlTokenKind kind)
    {
        if (Current?.Kind != kind)
        {
            throw new SqlSyntaxException(string.Format(CultureInfo.InvariantCulture, "Expected {0} at token {1}.", kind, _position));
        }

        _position++;
    }

    private string ExpectIdentifier()
    {
        if (Current is { IsIdentifierLike: true } token)
        {
            _position++;
            return token.IdentifierValue;
        }

        throw new SqlSyntaxException(string.Format(CultureInfo.InvariantCulture, "Expected identifier at token {0}.", _position));
    }
}
