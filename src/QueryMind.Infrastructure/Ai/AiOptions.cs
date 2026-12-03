namespace QueryMind.Infrastructure.Ai;

public enum AiProviderKind
{
    /// <summary>Anthropic when its key is set, otherwise OpenAI when its key is set, otherwise rule-based.</summary>
    Auto,
    Anthropic,
    OpenAI,
    RuleBased,
}

public sealed class AnthropicProviderOptions
{
    public string? ApiKey { get; set; }

    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>Optional API base URL (proxy / gateway); the SDK default is used when empty.</summary>
    public string? BaseUrl { get; set; }

    public int MaxOutputTokens { get; set; } = 8000;
}

public sealed class OpenAiProviderOptions
{
    public string? ApiKey { get; set; }

    public string Model { get; set; } = "gpt-5";

    public string BaseUrl { get; set; } = "https://api.openai.com/v1/";
}

/// <summary>Configuration of the hybrid explanation provider (section <c>QueryMind:Ai</c>).</summary>
public sealed class AiOptions
{
    public const string SectionName = "QueryMind:Ai";

    public AiProviderKind Provider { get; set; } = AiProviderKind.Auto;

    public AnthropicProviderOptions Anthropic { get; set; } = new();

    public OpenAiProviderOptions OpenAI { get; set; } = new();

    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>Resolves <see cref="AiProviderKind.Auto"/> into the provider that will actually be used.</summary>
    public AiProviderKind ResolveProvider() => Provider switch
    {
        AiProviderKind.Auto when !string.IsNullOrWhiteSpace(Anthropic.ApiKey) => AiProviderKind.Anthropic,
        AiProviderKind.Auto when !string.IsNullOrWhiteSpace(OpenAI.ApiKey) => AiProviderKind.OpenAI,
        AiProviderKind.Auto => AiProviderKind.RuleBased,
        _ => Provider,
    };

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (TimeoutSeconds <= 0)
        {
            errors.Add("Ai:TimeoutSeconds must be positive.");
        }

        if (Provider == AiProviderKind.Anthropic && string.IsNullOrWhiteSpace(Anthropic.ApiKey))
        {
            errors.Add("Ai:Provider is Anthropic but Ai:Anthropic:ApiKey is empty.");
        }

        if (Provider == AiProviderKind.OpenAI && string.IsNullOrWhiteSpace(OpenAI.ApiKey))
        {
            errors.Add("Ai:Provider is OpenAI but Ai:OpenAI:ApiKey is empty.");
        }

        if (string.IsNullOrWhiteSpace(Anthropic.Model) || string.IsNullOrWhiteSpace(OpenAI.Model))
        {
            errors.Add("Ai model names must not be empty.");
        }

        if (Anthropic.MaxOutputTokens <= 0)
        {
            errors.Add("Ai:Anthropic:MaxOutputTokens must be positive.");
        }

        if (!Uri.TryCreate(OpenAI.BaseUrl, UriKind.Absolute, out _))
        {
            errors.Add("Ai:OpenAI:BaseUrl must be an absolute URL.");
        }

        return errors;
    }
}
