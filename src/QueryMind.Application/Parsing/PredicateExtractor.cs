using QueryMind.Domain.Analysis;

namespace QueryMind.Application.Parsing;

/// <summary>A classified predicate found in an expression, before relation resolution.</summary>
/// <param name="Column">The constrained column.</param>
/// <param name="Kind">B-tree oriented classification.</param>
/// <param name="Operator">Operator, normalised so that <see cref="Column"/> is on the left.</param>
/// <param name="ListSize">Number of IN-list values when known.</param>
/// <param name="OtherColumn">Column on the other side for column-to-column comparisons.</param>
/// <param name="ComparedTo">Text of the other operand when it is a constant.</param>
public sealed record ExtractedPredicate(
    ColumnExpression Column,
    PredicateKind Kind,
    string Operator,
    int? ListSize = null,
    ColumnExpression? OtherColumn = null,
    string? ComparedTo = null);

/// <summary>Turns boolean expressions into column predicates that index selection can reason about.</summary>
public static class PredicateExtractor
{
    private static readonly HashSet<string> RangeOperators = new(StringComparer.Ordinal) { "<", ">", "<=", ">=" };

    private static readonly HashSet<string> PatternOperators = new(StringComparer.Ordinal)
    {
        "~~", "!~~", "~~*", "!~~*", "~", "~*", "!~", "!~*",
    };

    public static IReadOnlyList<ExtractedPredicate> Extract(string? expressionText)
    {
        SqlExpression? expression = ExpressionParser.TryParse(expressionText);
        return expression is null ? Array.Empty<ExtractedPredicate>() : Extract(expression);
    }

    public static IReadOnlyList<ExtractedPredicate> Extract(SqlExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var result = new List<ExtractedPredicate>();
        foreach (SqlExpression conjunct in expression.Conjuncts())
        {
            Classify(conjunct, result);
        }

        return result;
    }

    private static void Classify(SqlExpression conjunct, List<ExtractedPredicate> result)
    {
        switch (conjunct)
        {
            case BinaryExpression binary:
                ClassifyComparison(binary.Left, binary.Operator, binary.Right, result);
                break;
            case QuantifiedExpression quantified:
                ClassifyQuantified(quantified, result);
                break;
            case NullTestExpression nullTest when nullTest.Operand.StripCasts() is ColumnExpression column:
                result.Add(new ExtractedPredicate(column, nullTest.IsNegated ? PredicateKind.IsNotNull : PredicateKind.IsNull, nullTest.IsNegated ? "IS NOT NULL" : "IS NULL"));
                break;
            case LogicalExpression { Operator: LogicalOperator.Or } or:
                AddAll(or, PredicateKind.Disjunction, "OR", result);
                break;
            case NotExpression not:
                AddAll(not, PredicateKind.Other, "NOT", result);
                break;
            case ColumnExpression booleanColumn:
                result.Add(new ExtractedPredicate(booleanColumn, PredicateKind.Equality, "=", ComparedTo: "TRUE"));
                break;
            default:
                AddAll(conjunct, PredicateKind.Other, "?", result);
                break;
        }
    }

    private static void ClassifyComparison(SqlExpression leftSide, string op, SqlExpression rightSide, List<ExtractedPredicate> result)
    {
        SqlExpression left = leftSide.StripCasts();
        SqlExpression right = rightSide.StripCasts();
        bool leftIsColumn = left is ColumnExpression;
        bool rightIsColumn = right is ColumnExpression;
        bool leftConstant = !leftSide.Columns().Any();
        bool rightConstant = !rightSide.Columns().Any();

        if (leftIsColumn && rightIsColumn)
        {
            var l = (ColumnExpression)left;
            var r = (ColumnExpression)right;
            PredicateKind kind = KindFor(op);
            result.Add(new ExtractedPredicate(l, kind, op, OtherColumn: r));
            result.Add(new ExtractedPredicate(r, kind, Flip(op), OtherColumn: l));
            return;
        }

        if (leftIsColumn && rightConstant)
        {
            result.Add(new ExtractedPredicate((ColumnExpression)left, KindFor(op), op, ComparedTo: Describe(rightSide)));
            return;
        }

        if (rightIsColumn && leftConstant)
        {
            string flipped = Flip(op);
            result.Add(new ExtractedPredicate((ColumnExpression)right, KindFor(flipped), flipped, ComparedTo: Describe(leftSide)));
            return;
        }

        // Expressions over columns (lower(email) = 'x', a + b > 3, json->>'k' = 'v'): need an expression index.
        if (leftConstant || rightConstant)
        {
            SqlExpression computed = leftConstant ? rightSide : leftSide;
            foreach (ColumnExpression column in computed.Columns().Distinct())
            {
                result.Add(new ExtractedPredicate(column, PredicateKind.FunctionOnColumn, op));
            }

            return;
        }

        AddAll(new BinaryExpression(leftSide, op, rightSide), PredicateKind.Other, op, result);
    }

    private static void ClassifyQuantified(QuantifiedExpression quantified, List<ExtractedPredicate> result)
    {
        SqlExpression left = quantified.Left.StripCasts();
        bool equalityAny = quantified.Operator == "=" && quantified.Quantifier == "ANY";
        if (left is ColumnExpression column && !quantified.Right.Columns().Any())
        {
            int? size = quantified.Right.StripCasts() is ArrayExpression array ? array.ElementCount : null;
            PredicateKind kind = equalityAny
                ? PredicateKind.InList
                : RangeOperators.Contains(quantified.Operator) ? PredicateKind.Range : PredicateKind.Other;
            result.Add(new ExtractedPredicate(column, kind, quantified.Operator + " " + quantified.Quantifier, size));
            return;
        }

        AddAll(quantified, PredicateKind.Other, quantified.Operator + " " + quantified.Quantifier, result);
    }

    private static void AddAll(SqlExpression expression, PredicateKind kind, string op, List<ExtractedPredicate> result)
    {
        foreach (ColumnExpression column in expression.Columns().Distinct())
        {
            result.Add(new ExtractedPredicate(column, kind, op));
        }
    }

    private static PredicateKind KindFor(string op)
    {
        if (op == "=" || op == "IS NOT DISTINCT FROM")
        {
            return PredicateKind.Equality;
        }

        if (RangeOperators.Contains(op))
        {
            return PredicateKind.Range;
        }

        if (op is "<>" or "!=" or "IS DISTINCT FROM")
        {
            return PredicateKind.NotEqual;
        }

        return PatternOperators.Contains(op) ? PredicateKind.PatternMatch : PredicateKind.Other;
    }

    private static string Flip(string op) => op switch
    {
        "<" => ">",
        ">" => "<",
        "<=" => ">=",
        ">=" => "<=",
        "@>" => "<@",
        "<@" => "@>",
        _ => op,
    };

    private static string Describe(SqlExpression expression) => expression.StripCasts() switch
    {
        ConstantExpression constant => constant.Text,
        FunctionExpression function => function.Name + "(...)",
        ArrayExpression array => array.ElementCount is int n ? $"array[{n}]" : "array",
        _ => "expression",
    };
}
