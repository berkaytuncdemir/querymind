using QueryMind.Application.Parsing;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Indexing;

namespace QueryMind.Application.Tests;

public sealed class ExpressionParsingTests
{
    [Fact]
    public void Tokenizer_handles_quotes_casts_parameters_and_comments()
    {
        IReadOnlyList<SqlToken> tokens = SqlTokenizer.Tokenize("SELECT \"Order\"\"Id\", 'it''s'::text, E'a\\'b', $1, $$x$$ -- c\n/* block /* nested */ */ >= 1.5e3");

        Assert.Equal(
            new[]
            {
                SqlTokenKind.Identifier, SqlTokenKind.QuotedIdentifier, SqlTokenKind.Comma, SqlTokenKind.StringLiteral,
                SqlTokenKind.Cast, SqlTokenKind.Identifier, SqlTokenKind.Comma, SqlTokenKind.StringLiteral, SqlTokenKind.Comma,
                SqlTokenKind.Parameter, SqlTokenKind.Comma, SqlTokenKind.StringLiteral, SqlTokenKind.Operator, SqlTokenKind.Number,
            },
            tokens.Select(t => t.Kind));
        Assert.Equal("Order\"Id", tokens[1].Text);
        Assert.Equal("it's", tokens[3].Text);
        Assert.Equal("a'b", tokens[7].Text);
        Assert.Equal("x", tokens[11].Text);
        Assert.Equal(">=", tokens[12].Text);
        Assert.Equal("1.5e3", tokens[13].Text);
    }

    [Theory]
    [InlineData("'unterminated")]
    [InlineData("\"unterminated")]
    [InlineData("/* open")]
    [InlineData("a \\ b")]
    public void Tokenizer_rejects_invalid_text(string text)
    {
        Assert.Throws<SqlSyntaxException>(() => SqlTokenizer.Tokenize(text));
    }

    [Fact]
    public void Extracts_conjuncts_from_explain_filter()
    {
        IReadOnlyList<ExtractedPredicate> predicates = PredicateExtractor.Extract(
            "((orders.customer_id = 42) AND ((orders.status)::text = 'shipped'::text) AND (orders.created_at >= '2024-01-01 00:00:00'::timestamp without time zone))");

        Assert.Collection(
            predicates,
            p => Assert.Equal(("orders", "customer_id", PredicateKind.Equality, "42"), (p.Column.Qualifier, p.Column.Name, p.Kind, p.ComparedTo)),
            p => Assert.Equal(("status", PredicateKind.Equality), (p.Column.Name, p.Kind)),
            p => Assert.Equal(("created_at", PredicateKind.Range, ">="), (p.Column.Name, p.Kind, p.Operator)));
    }

    [Fact]
    public void Flips_operator_when_constant_is_on_the_left()
    {
        ExtractedPredicate predicate = Assert.Single(PredicateExtractor.Extract("(100 < amount)"));

        Assert.Equal("amount", predicate.Column.Name);
        Assert.Equal(">", predicate.Operator);
        Assert.Equal(PredicateKind.Range, predicate.Kind);
    }

    [Fact]
    public void Recognises_in_lists_with_element_count()
    {
        ExtractedPredicate fromExplain = Assert.Single(PredicateExtractor.Extract("(events.kind = ANY ('{click,view,\"add to cart\"}'::text[]))"));
        ExtractedPredicate fromSql = Assert.Single(PredicateExtractor.Extract("status IN ('a', 'b')"));
        ExtractedPredicate fromArray = Assert.Single(PredicateExtractor.Extract("id = ANY (ARRAY[1, 2, 3, 4])"));

        Assert.Equal((PredicateKind.InList, 3), (fromExplain.Kind, fromExplain.ListSize!.Value));
        Assert.Equal((PredicateKind.InList, 2), (fromSql.Kind, fromSql.ListSize!.Value));
        Assert.Equal((PredicateKind.InList, 4), (fromArray.Kind, fromArray.ListSize!.Value));
    }

    [Fact]
    public void Column_to_column_equality_is_reported_for_both_sides()
    {
        IReadOnlyList<ExtractedPredicate> predicates = PredicateExtractor.Extract("(o.customer_id = c.id)");

        Assert.Equal(2, predicates.Count);
        Assert.Equal(("o", "customer_id", "c"), (predicates[0].Column.Qualifier, predicates[0].Column.Name, predicates[0].OtherColumn!.Qualifier));
        Assert.Equal(("c", "id", "o"), (predicates[1].Column.Qualifier, predicates[1].Column.Name, predicates[1].OtherColumn!.Qualifier));
    }

    [Theory]
    [InlineData("(lower(email) = 'x'::text)", PredicateKind.FunctionOnColumn)]
    [InlineData("((a + 1) > 5)", PredicateKind.FunctionOnColumn)]
    [InlineData("((name)::text ~~ 'abc%'::text)", PredicateKind.PatternMatch)]
    [InlineData("name ILIKE '%x%'", PredicateKind.PatternMatch)]
    [InlineData("(status <> 'x'::text)", PredicateKind.NotEqual)]
    [InlineData("(deleted_at IS NULL)", PredicateKind.IsNull)]
    [InlineData("(deleted_at IS NOT NULL)", PredicateKind.IsNotNull)]
    [InlineData("((a = 1) OR (a = 2))", PredicateKind.Disjunction)]
    [InlineData("(NOT is_active)", PredicateKind.Other)]
    [InlineData("is_active", PredicateKind.Equality)]
    [InlineData("(tags @> '{x}'::text[])", PredicateKind.Other)]
    public void Classifies_predicates(string expression, PredicateKind expected)
    {
        IReadOnlyList<ExtractedPredicate> predicates = PredicateExtractor.Extract(expression);

        Assert.NotEmpty(predicates);
        Assert.All(predicates, p => Assert.Equal(expected, p.Kind));
    }

    [Fact]
    public void Between_becomes_two_range_predicates()
    {
        IReadOnlyList<ExtractedPredicate> predicates = PredicateExtractor.Extract("created_at BETWEEN '2024-01-01' AND '2024-02-01' AND user_id = $1");

        Assert.Equal(new[] { ">=", "<=", "=" }, predicates.Select(p => p.Operator));
        Assert.Equal(PredicateKind.Equality, predicates[2].Kind);
        Assert.Equal("$1", predicates[2].ComparedTo);
    }

    [Theory]
    [InlineData("(x = (SubPlan 1))")]
    [InlineData("(NOT (hashed SubPlan 1))")]
    [InlineData("(CASE WHEN (a > 1) THEN b ELSE c END = 3)")]
    [InlineData("(EXISTS (SELECT 1 FROM t WHERE t.a = x.a))")]
    [InlineData("(arr[1] = 3)")]
    [InlineData("(created_at > (now() - '1 day'::interval))")]
    [InlineData("(created_at > CURRENT_DATE)")]
    [InlineData("(d >= date '2024-01-01')")]
    [InlineData("((payload ->> 'k'::text) = 'v'::text)")]
    [InlineData("(extract(year FROM created_at) = 2024)")]
    [InlineData("(name COLLATE \"C\" = 'x')")]
    [InlineData("(price = -5)")]
    public void Parses_exotic_expressions_without_throwing(string expression)
    {
        SqlExpression? parsed = ExpressionParser.TryParse(expression);

        Assert.NotNull(parsed);
    }

    [Fact]
    public void Niladic_value_functions_are_constants_not_columns()
    {
        ExtractedPredicate predicate = Assert.Single(PredicateExtractor.Extract("(created_at > CURRENT_TIMESTAMP)"));

        Assert.Equal("created_at", predicate.Column.Name);
        Assert.Equal(PredicateKind.Range, predicate.Kind);
    }

    [Fact]
    public void Malformed_expression_yields_no_predicates()
    {
        Assert.Empty(PredicateExtractor.Extract("((a = 1)"));
        Assert.Empty(PredicateExtractor.Extract((string?)null));
        Assert.Null(ExpressionParser.TryParse("   "));
    }

    [Theory]
    [InlineData("o.created_at DESC", "created_at", SortDirection.Descending, null)]
    [InlineData("created_at", "created_at", SortDirection.Ascending, null)]
    [InlineData("\"Name\" ASC NULLS FIRST", "Name", SortDirection.Ascending, true)]
    [InlineData("a.b DESC NULLS LAST", "b", SortDirection.Descending, false)]
    [InlineData("x USING >", "x", SortDirection.Descending, null)]
    public void Parses_sort_keys(string text, string column, SortDirection direction, bool? nullsFirst)
    {
        ParsedSortKey key = SortKeyParser.TryParse(text)!;

        Assert.Equal(column, key.Column!.Name);
        Assert.Equal(direction, key.Direction);
        Assert.Equal(nullsFirst, key.NullsFirst);
    }

    [Fact]
    public void Expression_sort_keys_have_no_column()
    {
        Assert.Null(SortKeyParser.TryParse("(lower(name))")!.Column);
        Assert.Null(SortKeyParser.TryParse(""));
        Assert.Null(SortKeyParser.TryParse("DESC"));
    }
}
