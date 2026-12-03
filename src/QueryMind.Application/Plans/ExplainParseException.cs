namespace QueryMind.Application.Plans;

/// <summary>Raised when EXPLAIN (FORMAT JSON) output is malformed; <see cref="JsonPath"/> locates the problem.</summary>
public sealed class ExplainParseException : Exception
{
    public ExplainParseException()
    {
    }

    public ExplainParseException(string message)
        : base(message)
    {
    }

    public ExplainParseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ExplainParseException(string message, string jsonPath, Exception? innerException = null)
        : base($"{message} (at {jsonPath})", innerException)
    {
        JsonPath = jsonPath;
    }

    public string? JsonPath { get; }
}
