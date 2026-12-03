using Microsoft.Extensions.Logging.Abstractions;
using QueryMind.Application.Explanations;
using QueryMind.Application.Plans;
using QueryMind.Infrastructure.Ai;

namespace QueryMind.Infrastructure.Tests;

public sealed class HybridPlanExplanationProviderTests
{
    private const string ValidAnswer = """
        {"summary": "The orders scan reads every row to find 11.",
         "rootCauses": [{"code": "MissingIndex", "nodeId": 0, "severity": "Critical", "title": "No index on customer_id",
                         "explanation": "999,989 rows removed by filter", "recommendation": "CREATE INDEX ON orders (customer_id)"},
                        {"code": "Other", "nodeId": 99, "severity": "loud", "title": "Unknown node", "explanation": "x", "recommendation": "y"}],
         "rewrites": [{"title": "Index", "sql": "CREATE INDEX ON orders (customer_id)", "rationale": "Selective equality", "isDdl": true},
                      {"title": "Empty", "sql": "", "rationale": "dropped", "isDdl": false}]}
        """;

    [Fact]
    public async Task Without_llm_the_rule_based_result_is_returned()
    {
        HybridPlanExplanationProvider provider = Create(null);

        PlanExplanation result = await provider.ExplainAsync(TestPlans.Request(), CancellationToken.None);

        Assert.Equal("rule-based", provider.Name);
        Assert.Equal("rule-based", result.Provider);
        Assert.False(result.IsAiGenerated);
        Assert.Null(result.FallbackReason);
        Assert.Equal(nameof(FindingCode.SelectiveSequentialScan), result.RootCauses[0].Code);
    }

    [Fact]
    public async Task Llm_answer_is_parsed_and_sanitised()
    {
        var llm = new FakeLlm(_ => new LlmCompletion(ValidAnswer, "claude-opus-5-5", Refused: false));
        HybridPlanExplanationProvider provider = Create(llm);

        PlanExplanation result = await provider.ExplainAsync(TestPlans.Request(), CancellationToken.None);

        Assert.Equal("hybrid:fake", provider.Name);
        Assert.Equal("fake:claude-opus-5-5", result.Provider);
        Assert.True(result.IsAiGenerated);
        Assert.Equal(2, result.RootCauses.Count);
        Assert.Equal(0, result.RootCauses[0].NodeId);
        Assert.Equal(FindingSeverity.Critical, result.RootCauses[0].Severity);
        Assert.Null(result.RootCauses[1].NodeId);
        Assert.Equal(FindingSeverity.Info, result.RootCauses[1].Severity);
        QueryRewrite rewrite = Assert.Single(result.Rewrites);
        Assert.True(rewrite.IsDdl);
        Assert.NotEmpty(result.Findings);

        LlmPrompt prompt = Assert.Single(llm.Prompts);
        Assert.Contains("[0] Seq Scan on orders", prompt.User, StringComparison.Ordinal);
        Assert.Contains("removed_by_filter=999989", prompt.User, StringComparison.Ordinal);
        Assert.Contains("SelectiveSequentialScan", prompt.User, StringComparison.Ordinal);
        Assert.Equal(ExplanationPromptBuilder.SchemaName, prompt.SchemaName);
        Assert.Equal("object", prompt.Schema.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("not json", "invalid JSON")]
    [InlineData("""{"summary": "", "rootCauses": [], "rewrites": []}""", "empty explanation")]
    public async Task Unusable_answers_fall_back_to_rules(string answer, string reason)
    {
        HybridPlanExplanationProvider provider = Create(new FakeLlm(_ => new LlmCompletion(answer, "m", Refused: false)));

        PlanExplanation result = await provider.ExplainAsync(TestPlans.Request(), CancellationToken.None);

        Assert.False(result.IsAiGenerated);
        Assert.Contains(reason, result.FallbackReason, StringComparison.Ordinal);
        Assert.NotEmpty(result.RootCauses);
    }

    [Fact]
    public async Task Refusals_and_failures_fall_back_to_rules()
    {
        PlanExplanation refused = await Create(new FakeLlm(_ => new LlmCompletion(string.Empty, "m", Refused: true, "policy")))
            .ExplainAsync(TestPlans.Request(), CancellationToken.None);
        PlanExplanation failed = await Create(new FakeLlm(_ => throw new HttpRequestException("connection refused")))
            .ExplainAsync(TestPlans.Request(), CancellationToken.None);

        Assert.Contains("declined", refused.FallbackReason, StringComparison.Ordinal);
        Assert.Contains("connection refused", failed.FallbackReason, StringComparison.Ordinal);
        Assert.False(failed.IsAiGenerated);
    }

    [Fact]
    public async Task Timeouts_fall_back_but_caller_cancellation_propagates()
    {
        var slow = new FakeLlm(_ => throw new InvalidOperationException("unreachable"), delay: TimeSpan.FromSeconds(30));
        PlanExplanation timedOut = await Create(slow, TimeSpan.FromMilliseconds(50)).ExplainAsync(TestPlans.Request(), CancellationToken.None);
        Assert.Contains("did not answer", timedOut.FallbackReason, StringComparison.Ordinal);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(slow).ExplainAsync(TestPlans.Request(), cancelled.Token));
    }

    private static HybridPlanExplanationProvider Create(ILlmClient? llm, TimeSpan? timeout = null)
        => new(TestPlans.Rules(), llm, new ExplanationPromptBuilder(), timeout ?? TimeSpan.FromSeconds(10), NullLogger<HybridPlanExplanationProvider>.Instance);

    private sealed class FakeLlm : ILlmClient
    {
        private readonly Func<LlmPrompt, LlmCompletion> _answer;
        private readonly TimeSpan _delay;

        public FakeLlm(Func<LlmPrompt, LlmCompletion> answer, TimeSpan? delay = null)
        {
            _answer = answer;
            _delay = delay ?? TimeSpan.Zero;
        }

        public List<LlmPrompt> Prompts { get; } = [];

        public string ProviderName => "fake";

        public async Task<LlmCompletion> CompleteAsync(LlmPrompt prompt, CancellationToken cancellationToken)
        {
            Prompts.Add(prompt);
            if (_delay > TimeSpan.Zero)
            {
                await Task.Delay(_delay, cancellationToken);
            }

            return _answer(prompt);
        }
    }
}
