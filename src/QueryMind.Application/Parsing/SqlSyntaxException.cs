namespace QueryMind.Application.Parsing;

/// <summary>Raised when SQL or EXPLAIN expression text cannot be tokenized or parsed.</summary>
public sealed class SqlSyntaxException : Exception
{
    public SqlSyntaxException()
    {
    }

    public SqlSyntaxException(string message)
        : base(message)
    {
    }

    public SqlSyntaxException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
