namespace QueryMind.Application.Parsing;

/// <summary>Minimal expression tree sufficient for predicate and sort-key analysis.</summary>
public abstract record SqlExpression
{
    /// <summary>All column references contained in the expression.</summary>
    public abstract IEnumerable<ColumnExpression> Columns();
}

/// <summary>Column reference: <c>name</c>, <c>alias.name</c> or <c>schema.table.name</c>.</summary>
public sealed record ColumnExpression(string? Qualifier, string Name) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns()
    {
        yield return this;
    }
}

/// <summary>Literal, positional parameter, NULL/TRUE/FALSE or a niladic SQL value function.</summary>
public sealed record ConstantExpression(string Text) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Enumerable.Empty<ColumnExpression>();
}

/// <summary>An array value (ARRAY[...] or an array literal); <see cref="ElementCount"/> is null when unknown.</summary>
public sealed record ArrayExpression(int? ElementCount, IReadOnlyList<SqlExpression> Elements) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Elements.SelectMany(e => e.Columns());
}

public sealed record FunctionExpression(string Name, IReadOnlyList<SqlExpression> Arguments) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Arguments.SelectMany(a => a.Columns());
}

public sealed record CastExpression(SqlExpression Operand, string TypeName) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Operand.Columns();
}

/// <summary>Binary operator application (comparison, arithmetic, containment...).</summary>
public sealed record BinaryExpression(SqlExpression Left, string Operator, SqlExpression Right) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Left.Columns().Concat(Right.Columns());
}

/// <summary><c>left op ANY|ALL (right)</c>.</summary>
public sealed record QuantifiedExpression(SqlExpression Left, string Operator, string Quantifier, SqlExpression Right) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Left.Columns().Concat(Right.Columns());
}

public sealed record NullTestExpression(SqlExpression Operand, bool IsNegated) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Operand.Columns();
}

public enum LogicalOperator
{
    And,
    Or,
}

public sealed record LogicalExpression(LogicalOperator Operator, IReadOnlyList<SqlExpression> Operands) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Operands.SelectMany(o => o.Columns());
}

public sealed record NotExpression(SqlExpression Operand) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Operand.Columns();
}

/// <summary>Anything the analyser does not model (CASE, sub-plans, subscripts...). Columns inside are kept.</summary>
public sealed record OpaqueExpression(string Description, IReadOnlyList<SqlExpression> Children) : SqlExpression
{
    public override IEnumerable<ColumnExpression> Columns() => Children.SelectMany(c => c.Columns());
}

public static class SqlExpressionExtensions
{
    /// <summary>Removes casts: <c>(status)::text</c> → <c>status</c>.</summary>
    public static SqlExpression StripCasts(this SqlExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        while (expression is CastExpression cast)
        {
            expression = cast.Operand;
        }

        return expression;
    }

    /// <summary>Flattens nested ANDs into the list of conjuncts.</summary>
    public static IReadOnlyList<SqlExpression> Conjuncts(this SqlExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var result = new List<SqlExpression>();
        var stack = new Stack<SqlExpression>();
        stack.Push(expression);
        while (stack.Count > 0)
        {
            SqlExpression current = stack.Pop();
            if (current is LogicalExpression { Operator: LogicalOperator.And } and)
            {
                for (int i = and.Operands.Count - 1; i >= 0; i--)
                {
                    stack.Push(and.Operands[i]);
                }
            }
            else
            {
                result.Add(current);
            }
        }

        return result;
    }
}
