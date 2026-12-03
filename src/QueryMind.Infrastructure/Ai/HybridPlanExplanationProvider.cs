using System.Text.Json;
using Microsoft.Extensions.Logging;
using QueryMind.Application.Explanations;
using QueryMind.Application.Plans;

namespace QueryMind.Infrastructure.Ai;

/// <summary>
/// Uses an LLM (Anthropic or OpenAI) when configured and falls back to the deterministic
/// <see cref="RuleBasedPlanAnalyzer"/> when no key is configured, the call fails, times out, is refused or returns
/// an unusable answer. The deterministic findings are always attached.
/// </summary>
public sealed partial class HybridPlanExplanationProvider : IPlanExplanationProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly RuleBasedPlanAnalyzer _rules;
    private readonly ILlmClient? _llm;
    private readonly ExplanationPromptBuilder _prompts;
    private readonly TimeSpan _timeout;
    private readonly ILogger<HybridPlanExplanationProvider> _logger;

    public HybridPlanExplanationProvider(
        RuleBasedPlanAnalyzer rules,
        ILlmClient? llm,
        ExplanationPromptBuilder prompts,
        TimeSpan timeout,
        ILogger<HybridPlanExplanationProvider> logger)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _llm = llm;
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _timeout = timeout;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string Name => _llm is null ? RuleBasedPlanAnalyzer.ProviderName : "hybrid:" + _llm.ProviderName;

    public async Task<PlanExplanation> ExplainAsync(PlanExplanationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        PlanExplanation deterministic = _rules.Explain(request);
        if (_llm is null)
        {
            return deterministic;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            LlmCompletion completion = await _llm.CompleteAsync(_prompts.Build(request, deterministic), timeout.Token).ConfigureAwait(false);
            if (completion.Refused)
            {
                return Fallback(deterministic, $"{_llm.ProviderName} declined the request: {completion.RefusalReason}");
            }

            return Parse(completion, request, deterministic);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            LogFallback(_logger, _llm.ProviderName, ex);
            return Fallback(deterministic, $"{_llm.ProviderName} did not answer within {_timeout.TotalSeconds:0} s.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFallback(_logger, _llm.ProviderName, ex);
            return Fallback(deterministic, $"{_llm.ProviderName} call failed: {ex.Message}");
        }
    }

    private PlanExplanation Parse(LlmCompletion completion, PlanExplanationRequest request, PlanExplanation deterministic)
    {
        LlmAnswer? answer;
        try
        {
            answer = JsonSerializer.Deserialize<LlmAnswer>(completion.Text, JsonOptions);
        }
        catch (JsonException ex)
        {
            LogFallback(_logger, _llm!.ProviderName, ex);
            return Fallback(deterministic, $"{_llm.ProviderName} returned invalid JSON.");
        }

        if (answer is null || string.IsNullOrWhiteSpace(answer.Summary))
        {
            return Fallback(deterministic, $"{_llm!.ProviderName} returned an empty explanation.");
        }

        var nodeIds = new HashSet<int>(request.Plan.Nodes.Select(n => n.Id));
        List<RootCause> causes = (answer.RootCauses ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c.Title))
            .Select(c => new RootCause(
                string.IsNullOrWhiteSpace(c.Code) ? "AiFinding" : c.Code,
                nodeIds.Contains(c.NodeId) ? c.NodeId : null,
                Enum.TryParse(c.Severity, ignoreCase: true, out FindingSeverity severity) ? severity : FindingSeverity.Info,
                c.Title!,
                c.Explanation ?? string.Empty,
                c.Recommendation ?? string.Empty))
            .ToList();
        List<QueryRewrite> rewrites = (answer.Rewrites ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r.Sql))
            .Select(r => new QueryRewrite(r.Title ?? "Rewrite", r.Sql!, r.Rationale ?? string.Empty, r.IsDdl))
            .ToList();

        string provider = string.IsNullOrWhiteSpace(completion.Model) ? _llm!.ProviderName : _llm!.ProviderName + ":" + completion.Model;
        return new PlanExplanation(provider, IsAiGenerated: true, answer.Summary, causes, rewrites, deterministic.Findings);
    }

    private static PlanExplanation Fallback(PlanExplanation deterministic, string reason) => deterministic with { FallbackReason = reason };

    [LoggerMessage(Level = LogLevel.Warning, Message = "LLM provider {Provider} failed; falling back to the rule-based analyzer")]
    private static partial void LogFallback(ILogger logger, string provider, Exception exception);

    private sealed record LlmAnswer(string? Summary, List<LlmRootCause>? RootCauses, List<LlmRewrite>? Rewrites);

    private sealed record LlmRootCause(string? Code, int NodeId, string? Severity, string? Title, string? Explanation, string? Recommendation);

    private sealed record LlmRewrite(string? Title, string? Sql, string? Rationale, bool IsDdl);
}
