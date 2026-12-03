using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Benchmarking;
using QueryMind.Application.Seeding;
using QueryMind.Application.Explanations;
using QueryMind.Application.Simulation;
using QueryMind.Infrastructure.Ai;
using QueryMind.Infrastructure.Benchmarking;
using QueryMind.Infrastructure.HypoPg;
using QueryMind.Infrastructure.Persistence;
using QueryMind.Infrastructure.Postgres;
using QueryMind.Infrastructure.Seeding;

namespace QueryMind.Infrastructure;

public static class DependencyInjection
{
    public const string OpenAiHttpClientName = "querymind-openai";

    /// <summary>
    /// Registers the PostgreSQL adapters (plan capture, statistics, HypoPG simulator, shadow benchmark), the hybrid
    /// AI explanation provider and the SQLite report store.
    /// </summary>
    public static IServiceCollection AddQueryMindInfrastructure(
        this IServiceCollection services,
        Action<DatabaseOptions>? configureDatabase = null,
        Action<AiOptions>? configureAi = null,
        Action<ShadowBenchmarkOptions>? configureBenchmark = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        AddValidatedOptions(services, configureDatabase, o => o.Validate(), "QueryMind:Database");
        AddValidatedOptions(services, configureAi, o => o.Validate(), "QueryMind:Ai");
        AddValidatedOptions(services, configureBenchmark, o => o.Validate(), "QueryMind:Benchmark");

        services.AddSingleton<IPostgresConnectionFactory, PostgresConnectionFactory>();
        services.AddSingleton<IPlanSource, PostgresPlanSource>();
        services.AddSingleton<IStatisticsSource, PostgresStatisticsSource>();
        services.AddSingleton<IDatabaseStatusProbe, DatabaseStatusProbe>();
        services.AddSingleton<IWhatIfSimulator, HypoPgWhatIfSimulator>();
        services.AddSingleton<IShadowBenchmarkRunner, ShadowBenchmarkRunner>();
        services.AddSingleton<IDemoDataSeeder, PostgresDemoDataSeeder>();
        services.AddSingleton<IReportStore, SqliteReportStore>();

        services.AddHttpClient(OpenAiHttpClientName);
        services.AddSingleton<ExplanationPromptBuilder>();
        services.AddSingleton(CreateLlmClientHolder);
        services.AddSingleton<IPlanExplanationProvider>(sp =>
        {
            AiOptions ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            return new HybridPlanExplanationProvider(
                sp.GetRequiredService<RuleBasedPlanAnalyzer>(),
                sp.GetRequiredService<LlmClientHolder>().Client,
                sp.GetRequiredService<ExplanationPromptBuilder>(),
                TimeSpan.FromSeconds(ai.TimeoutSeconds),
                sp.GetRequiredService<ILogger<HybridPlanExplanationProvider>>());
        });
        return services;
    }

    private static LlmClientHolder CreateLlmClientHolder(IServiceProvider services)
    {
        AiOptions ai = services.GetRequiredService<IOptions<AiOptions>>().Value;
        ILlmClient? client = ai.ResolveProvider() switch
        {
            AiProviderKind.Anthropic => new AnthropicLlmClient(ai.Anthropic, TimeSpan.FromSeconds(ai.TimeoutSeconds)),
            AiProviderKind.OpenAI => new OpenAiLlmClient(
                services.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAiHttpClientName),
                ai.OpenAI),
            _ => null,
        };
        return new LlmClientHolder(client);
    }

    private static void AddValidatedOptions<TOptions>(
        IServiceCollection services,
        Action<TOptions>? configure,
        Func<TOptions, IReadOnlyList<string>> validate,
        string section)
        where TOptions : class
    {
        OptionsBuilder<TOptions> options = services.AddOptions<TOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        options.Validate(o => validate(o).Count == 0, $"Invalid {section} configuration.").ValidateOnStart();
    }

    /// <summary>Wraps the optional LLM client so that "no client" can be registered in DI.</summary>
    internal sealed record LlmClientHolder(ILlmClient? Client);
}
