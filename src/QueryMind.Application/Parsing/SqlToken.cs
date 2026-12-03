namespace QueryMind.Application.Parsing;

public enum SqlTokenKind
{
    Identifier,
    QuotedIdentifier,
    StringLiteral,
    Number,
    Parameter,
    Operator,
    Cast,
    LeftParen,
    RightParen,
    LeftBracket,
    RightBracket,
    Comma,
    Dot,
    Semicolon,
}

/// <summary>A lexical token of PostgreSQL SQL / EXPLAIN expression text.</summary>
public readonly record struct SqlToken(SqlTokenKind Kind, string Text, int Position)
{
    /// <summary>True for an unquoted identifier equal (case-insensitively) to <paramref name="keyword"/>.</summary>
    public bool IsKeyword(string keyword)
        => Kind == SqlTokenKind.Identifier && string.Equals(Text, keyword, StringComparison.OrdinalIgnoreCase);

    public bool IsOperator(string op) => Kind == SqlTokenKind.Operator && string.Equals(Text, op, StringComparison.Ordinal);

    /// <summary>Identifier value with PostgreSQL case folding applied to unquoted names.</summary>
    public string IdentifierValue => Kind == SqlTokenKind.Identifier ? Text.ToLowerInvariant() : Text;

    public bool IsIdentifierLike => Kind is SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier;
}
