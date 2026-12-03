using System.Net;
using System.Text;
using System.Text.Json;
using QueryMind.Infrastructure.Ai;

namespace QueryMind.Infrastructure.Tests;

public sealed class LlmClientTests
{
    private static readonly LlmPrompt Prompt = new(
        "system text",
        "user text",
        JsonDocument.Parse("""{"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"],"additionalProperties":false}""").RootElement.Clone(),
        "plan_explanation");

    [Fact]
    public async Task OpenAi_client_sends_strict_json_schema_and_reads_content()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"model": "gpt-5", "choices": [{"finish_reason": "stop", "message": {"role": "assistant", "content": "{\"summary\":\"ok\"}", "refusal": null}}]}
            """);
        using var http = new HttpClient(handler);
        var client = new OpenAiLlmClient(http, new OpenAiProviderOptions { ApiKey = "sk-test", Model = "gpt-5", BaseUrl = "https://llm.example/v1" });

        LlmCompletion completion = await client.CompleteAsync(Prompt, CancellationToken.None);

        Assert.Equal("{\"summary\":\"ok\"}", completion.Text);
        Assert.Equal("gpt-5", completion.Model);
        Assert.False(completion.Refused);
        Assert.Equal(new Uri("https://llm.example/v1/chat/completions"), handler.LastRequest!.RequestUri);
        Assert.Equal("Bearer sk-test", handler.LastRequest.Headers.Authorization!.ToString());
        using JsonDocument body = JsonDocument.Parse(handler.LastBody!);
        JsonElement format = body.RootElement.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.Equal("system", body.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public void OpenAi_refusals_and_truncation_are_detected()
    {
        LlmCompletion refused = OpenAiLlmClient.Parse("""{"model":"m","choices":[{"message":{"content":null,"refusal":"no"}}]}""");
        Assert.True(refused.Refused);
        Assert.Equal("no", refused.RefusalReason);

        Assert.Throws<LlmProviderException>(() => OpenAiLlmClient.Parse("""{"choices":[{"finish_reason":"length","message":{"content":"{"}}]}"""));
        Assert.Throws<LlmProviderException>(() => OpenAiLlmClient.Parse("""{"choices":[]}"""));
        Assert.Throws<LlmProviderException>(() => OpenAiLlmClient.Parse("<html>"));
    }

    [Fact]
    public async Task OpenAi_http_errors_raise_provider_exception()
    {
        using var http = new HttpClient(new StubHandler(HttpStatusCode.Unauthorized, """{"error":"bad key"}"""));
        var client = new OpenAiLlmClient(http, new OpenAiProviderOptions { ApiKey = "sk-test" });

        LlmProviderException error = await Assert.ThrowsAsync<LlmProviderException>(() => client.CompleteAsync(Prompt, CancellationToken.None));

        Assert.Contains("401", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anthropic_client_uses_structured_output_and_reads_text_blocks()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"id": "msg_1", "type": "message", "role": "assistant", "model": "claude-opus-5-5",
             "content": [{"type": "text", "text": "{\"summary\":\"ok\"}"}],
             "stop_reason": "end_turn", "stop_sequence": null,
             "usage": {"input_tokens": 10, "output_tokens": 5}}
            """);
        using var http = new HttpClient(handler);
        using var client = new AnthropicLlmClient(new AnthropicProviderOptions { ApiKey = "sk-ant-test", BaseUrl = "https://anthropic.example" }, TimeSpan.FromSeconds(10), http);

        LlmCompletion completion = await client.CompleteAsync(Prompt, CancellationToken.None);

        Assert.Equal("{\"summary\":\"ok\"}", completion.Text);
        Assert.Equal("claude-opus-5-5", completion.Model);
        Assert.StartsWith("https://anthropic.example/", handler.LastRequest!.RequestUri!.ToString(), StringComparison.Ordinal);
        using JsonDocument body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("claude-opus-5-5", body.RootElement.GetProperty("model").GetString());
        Assert.Equal("system text", body.RootElement.GetProperty("system").GetString());
        JsonElement output = body.RootElement.GetProperty("output_config");
        Assert.Equal("json_schema", output.GetProperty("format").GetProperty("type").GetString());
        Assert.Equal("medium", output.GetProperty("effort").GetString());
    }

    [Fact]
    public async Task Anthropic_refusal_is_reported()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"id": "msg_2", "type": "message", "role": "assistant", "model": "claude-opus-5-5", "content": [],
             "stop_reason": "refusal", "stop_sequence": null, "usage": {"input_tokens": 10, "output_tokens": 0}}
            """);
        using var http = new HttpClient(handler);
        using var client = new AnthropicLlmClient(new AnthropicProviderOptions { ApiKey = "sk-ant-test" }, TimeSpan.FromSeconds(10), http);

        LlmCompletion completion = await client.CompleteAsync(Prompt, CancellationToken.None);

        Assert.True(completion.Refused);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public StubHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") };
        }
    }
}
