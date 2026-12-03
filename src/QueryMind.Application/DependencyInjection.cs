using Microsoft.Extensions.DependencyInjection;
using QueryMind.Application.Advisor;
using QueryMind.Application.Analysis;
using QueryMind.Application.Costing;
using QueryMind.Application.Explanations;
using QueryMind.Application.Indexing;
using QueryMind.Application.Live;
using QueryMind.Application.Parsing;
using QueryMind.Application.Plans;
using QueryMind.Application.Selection;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Costing;

namespace QueryMind.Application;

public static class DependencyInjection
{
    /// <summary>Registers the deterministic QueryMind engine. All services are stateless singletons.</summary>
    public static IServiceCollection AddQueryMindApplication(
        this IServiceCollection services,
        PlannerCostParameters? plannerCosts = null,
        WriteCostParameters? writeCosts = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(plannerCosts ?? PlannerCostParameters.Default);
        services.AddSingleton(writeCosts ?? WriteCostParameters.Default);
        services.AddSingleton<ExplainJsonParser>();
        services.AddSingleton<SqlStatementInspector>();
        services.AddSingleton<WorkloadBuilder>();
        services.AddSingleton<PlanBottleneckDetector>();
        services.AddSingleton<ScanAccessExtractor>();
        services.AddSingleton<IndexCandidateGenerator>();
        services.AddSingleton<IWhatIfCostEstimator, AnalyticalCostEstimator>();
        services.AddSingleton<WritePenaltyModel>();
        services.AddSingleton<WorkloadCostModelBuilder>();
        services.AddSingleton<IIndexSelectionStrategy, GreedyIndexSelector>();
        services.AddSingleton<IIndexSelectionStrategy>(_ => new KnapsackIndexSelector());
        services.AddSingleton(_ => new LocalSearchRefiner());
        services.AddSingleton<IndexSelectionEngine>();
        services.AddSingleton<IndexAdvisor>();
        services.AddSingleton<SqlRewriteAdvisor>();
        services.AddSingleton<RuleBasedPlanAnalyzer>();
        services.AddTransient<LiveWorkloadAdvisor>();
        return services;
    }
}
