namespace QueryMind.Application.Abstractions;

/// <summary>Raised when a database role (target or shadow) is not configured or cannot be reached.</summary>
public sealed class DatabaseUnavailableException : Exception
{
    public DatabaseUnavailableException()
    {
    }

    public DatabaseUnavailableException(string message)
        : base(message)
    {
    }

    public DatabaseUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Raised when a statement cannot be planned or executed by PostgreSQL for a given workload query.</summary>
public sealed class QueryExecutionException : Exception
{
    public QueryExecutionException()
    {
    }

    public QueryExecutionException(string message)
        : base(message)
    {
    }

    public QueryExecutionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public QueryExecutionException(string queryId, string message, Exception innerException)
        : base($"Query '{queryId}': {message}", innerException)
    {
        QueryId = queryId;
    }

    public string? QueryId { get; }
}
