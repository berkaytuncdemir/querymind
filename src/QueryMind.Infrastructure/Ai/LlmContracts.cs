using System.Text.Json;

namespace QueryMind.Infrastructure.Ai;

/// <summary>A provider-neutral prompt whose answer must conform to <see cref="Schema"/>.</summary>
public sealed record LlmPrompt(string System, string User, JsonElement Schema, string SchemaName);

public sealed record LlmCompletion(string Text, string Model, bool Refused, string? RefusalReason = null);

/// <summary>Minimal structured-output completion client implemented per LLM vendor.</summary>
public interface ILlmClient
{
    string ProviderName { get; }

    Task<LlmCompletion> CompleteAsync(LlmPrompt prompt, CancellationToken cancellationToken);
}

/// <summary>Raised when an LLM vendor returns an unusable response.</summary>
public sealed class LlmProviderException : Exception
{
    public LlmProviderException()
    {
    }

    public LlmProviderException(string message)
        : base(message)
    {
    }

    public LlmProviderException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
