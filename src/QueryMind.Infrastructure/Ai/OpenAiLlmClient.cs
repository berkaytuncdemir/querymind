using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QueryMind.Infrastructure.Ai;

/// <summary>OpenAI Chat Completions with <c>response_format: json_schema</c> (strict structured output).</summary>
public sealed class OpenAiLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly OpenAiProviderOptions _options;

    public OpenAiLlmClient(HttpClient http, OpenAiProviderOptions options)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new ArgumentException("An OpenAI API key is required.", nameof(options));
        }
    }

    public string ProviderName => "openai";

    public async Task<LlmCompletion> CompleteAsync(LlmPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var body = new JsonObject
        {
            ["model"] = _options.Model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = prompt.System },
                new JsonObject { ["role"] = "user", ["content"] = prompt.User },
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = prompt.SchemaName,
                    ["strict"] = true,
                    ["schema"] = JsonNode.Parse(prompt.Schema.GetRawText()),
                },
            },
        };

        var endpoint = new Uri(new Uri(EnsureTrailingSlash(_options.BaseUrl)), "chat/completions");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new LlmProviderException($"OpenAI returned HTTP {(int)response.StatusCode}: {Truncate(payload, 500)}");
        }

        return Parse(payload);
    }

    internal static LlmCompletion Parse(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            string model = root.TryGetProperty("model", out JsonElement m) ? m.GetString() ?? string.Empty : string.Empty;
            JsonElement choices = root.GetProperty("choices");
            if (choices.GetArrayLength() == 0)
            {
                throw new LlmProviderException("OpenAI returned no choices.");
            }

            JsonElement choice = choices[0];
            JsonElement message = choice.GetProperty("message");
            if (message.TryGetProperty("refusal", out JsonElement refusal) && refusal.ValueKind == JsonValueKind.String)
            {
                return new LlmCompletion(string.Empty, model, Refused: true, refusal.GetString());
            }

            if (choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.GetString() == "length")
            {
                throw new LlmProviderException("The model response was truncated (finish_reason=length).");
            }

            string? content = message.TryGetProperty("content", out JsonElement c) ? c.GetString() : null;
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new LlmProviderException("OpenAI returned an empty message.");
            }

            return new LlmCompletion(content, model, Refused: false);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new LlmProviderException("OpenAI returned an unexpected payload.", ex);
        }
    }

    private static string EnsureTrailingSlash(string url) => url.EndsWith('/') ? url : url + "/";

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length] + "…";
}
