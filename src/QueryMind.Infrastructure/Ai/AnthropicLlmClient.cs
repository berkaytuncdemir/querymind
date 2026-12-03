using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;

namespace QueryMind.Infrastructure.Ai;

/// <summary>Claude through the official Anthropic .NET SDK, with structured JSON output.</summary>
public sealed class AnthropicLlmClient : ILlmClient, IDisposable
{
    private readonly IAnthropicClient _client;
    private readonly AnthropicProviderOptions _options;

    public AnthropicLlmClient(AnthropicProviderOptions options, TimeSpan timeout, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new ArgumentException("An Anthropic API key is required.", nameof(options));
        }

        string? baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl) ? null : options.BaseUrl;
        _client = new AnthropicClient
        {
            ApiKey = options.ApiKey,
            Timeout = timeout,
            MaxRetries = 2,
        }.WithOptions(o => o with
        {
            HttpClient = httpClient ?? o.HttpClient,
            BaseUrl = baseUrl ?? o.BaseUrl,
        });
    }

    public string ProviderName => "anthropic";

    public void Dispose() => _client.Dispose();

    public async Task<LlmCompletion> CompleteAsync(LlmPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        Dictionary<string, JsonElement> schema = prompt.Schema.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var parameters = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxOutputTokens,
            System = prompt.System,
            Messages = [new UserMessageParam { Content = prompt.User }],
            OutputConfig = new OutputConfig
            {
                Effort = Effort.Medium,
                Format = new JsonOutputFormat { Schema = schema },
            },
        };

        Message message = await _client.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        if (message.StopReason == "refusal")
        {
            return new LlmCompletion(string.Empty, message.Model, Refused: true, message.StopDetails?.Explanation ?? "The model declined the request.");
        }

        if (message.StopReason == "max_tokens")
        {
            throw new LlmProviderException("The model response was truncated (max_tokens reached).");
        }

        string text = string.Concat(message.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new LlmProviderException("The model returned no text content.");
        }

        return new LlmCompletion(text, message.Model, Refused: false);
    }
}
