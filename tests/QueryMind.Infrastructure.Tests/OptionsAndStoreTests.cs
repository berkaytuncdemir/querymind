using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QueryMind.Application;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Explanations;
using QueryMind.Infrastructure.Ai;
using QueryMind.Infrastructure.Benchmarking;
using QueryMind.Infrastructure.Persistence;
using QueryMind.Infrastructure.Postgres;

namespace QueryMind.Infrastructure.Tests;

public sealed class OptionsAndStoreTests
{
    [Theory]
    [InlineData(AiProviderKind.Auto, "a", "o", AiProviderKind.Anthropic)]
    [InlineData(AiProviderKind.Auto, null, "o", AiProviderKind.OpenAI)]
    [InlineData(AiProviderKind.Auto, null, null, AiProviderKind.RuleBased)]
    [InlineData(AiProviderKind.RuleBased, "a", "o", AiProviderKind.RuleBased)]
    [InlineData(AiProviderKind.OpenAI, "a", "o", AiProviderKind.OpenAI)]
    public void Ai_provider_resolution(AiProviderKind configured, string? anthropicKey, string? openAiKey, AiProviderKind expected)
    {
        var options = new AiOptions { Provider = configured, Anthropic = { ApiKey = anthropicKey }, OpenAI = { ApiKey = openAiKey } };

        Assert.Equal(expected, options.ResolveProvider());
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Ai_validation_rejects_explicit_provider_without_key()
    {
        Assert.NotEmpty(new AiOptions { Provider = AiProviderKind.Anthropic }.Validate());
        Assert.NotEmpty(new AiOptions { Provider = AiProviderKind.OpenAI }.Validate());
        Assert.NotEmpty(new AiOptions { TimeoutSeconds = 0 }.Validate());
        Assert.NotEmpty(new AiOptions { OpenAI = { BaseUrl = "not a url" } }.Validate());
    }

    [Fact]
    public void Database_and_benchmark_validation()
    {
        Assert.NotEmpty(new DatabaseOptions { TargetConnectionString = "Host=a", ShadowConnectionString = "Host=a" }.Validate());
        Assert.Empty(new DatabaseOptions { TargetConnectionString = "Host=a;Database=t", ShadowConnectionString = "Host=a;Database=s" }.Validate());
        Assert.NotEmpty(new ShadowBenchmarkOptions { StatementTimeoutSeconds = 0 }.Validate());
        Assert.NotEmpty(new ShadowBenchmarkOptions { IndexBuildTimeoutSeconds = -1 }.Validate());
    }

    [Theory]
    [InlineData("SELECT 1", 0)]
    [InlineData("SELECT * FROM t WHERE a = $1 AND b = $2", 2)]
    [InlineData("SELECT * FROM t WHERE a = $3", 3)]
    [InlineData("SELECT '$1' FROM t", 0)]
    public void Positional_parameters_are_counted(string sql, int expected)
    {
        Assert.Equal(expected, PostgresExplain.ParameterCount(sql));
        Assert.Equal(expected > 0, PostgresExplain.HasParameters(sql));
    }

    [Fact]
    public void Median_and_aggregation_helpers()
    {
        Assert.Equal(2, ShadowBenchmarkRunner.Median([3, 1, 2]));
        Assert.Equal(2.5, ShadowBenchmarkRunner.Median([4, 1, 3, 2]));
        Assert.Equal(0, ShadowBenchmarkRunner.Median([]));

        Application.Benchmarking.ExecutionMeasurement measurement = ShadowBenchmarkRunner.Aggregate([TestPlans.SeqScan(), TestPlans.SeqScan()], TestPlans.SeqScanJson);
        Assert.Equal(61.5, measurement.MedianExecutionMs);
        Assert.Equal(2112, measurement.SharedHitBlocks);
        Assert.Equal(6222, measurement.SharedReadBlocks);
        Assert.Empty(measurement.IndexesUsed);
    }

    [Fact]
    public async Task Sqlite_store_round_trips_and_lists_newest_first()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qm-store-{Guid.NewGuid():N}", "history.db");
        using var store = new SqliteReportStore(Options.Create(new DatabaseOptions { HistoryDatabasePath = path }));
        var older = new StoredReport(Guid.NewGuid(), ReportKind.ShadowBenchmark, DateTimeOffset.UtcNow.AddMinutes(-5), "old", """{"a":1}""");
        var newer = new StoredReport(Guid.NewGuid(), ReportKind.ShadowBenchmark, DateTimeOffset.UtcNow, "new", """{"a":2}""");
        var other = new StoredReport(Guid.NewGuid(), ReportKind.WhatIfSimulation, DateTimeOffset.UtcNow, "sim", "{}");

        await store.SaveAsync(older, CancellationToken.None);
        await store.SaveAsync(newer, CancellationToken.None);
        await store.SaveAsync(other, CancellationToken.None);
        await store.SaveAsync(older with { Title = "old (updated)" }, CancellationToken.None);

        StoredReport? loaded = await store.GetAsync(older.Id, CancellationToken.None);
        Assert.Equal("old (updated)", loaded!.Title);
        Assert.Equal("""{"a":1}""", loaded.PayloadJson);
        Assert.Equal(older.CreatedAt.ToUnixTimeMilliseconds(), loaded.CreatedAt.ToUnixTimeMilliseconds());
        Assert.Null(await store.GetAsync(Guid.NewGuid(), CancellationToken.None));

        IReadOnlyList<StoredReport> benchmarks = await store.ListAsync(ReportKind.ShadowBenchmark, 10, CancellationToken.None);
        Assert.Equal([newer.Id, older.Id], benchmarks.Select(r => r.Id));
        Assert.Equal(3, (await store.ListAsync(null, 10, CancellationToken.None)).Count);
        Assert.Single(await store.ListAsync(null, 1, CancellationToken.None));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Container_resolves_rule_based_provider_and_reports_unconfigured_databases()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQueryMindApplication();
        services.AddQueryMindInfrastructure(o => o.HistoryDatabasePath = Path.Combine(Path.GetTempPath(), $"qm-di-{Guid.NewGuid():N}.db"));
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.Equal("rule-based", provider.GetRequiredService<IPlanExplanationProvider>().Name);
        IReadOnlyList<DatabaseStatus> status = await provider.GetRequiredService<IDatabaseStatusProbe>().ProbeAsync(CancellationToken.None);
        Assert.All(status, s => Assert.False(s.Configured));
        await Assert.ThrowsAsync<DatabaseUnavailableException>(() => provider.GetRequiredService<IPlanSource>().ExplainAsync("SELECT 1", false, CancellationToken.None));
    }

    [Fact]
    public async Task Container_resolves_openai_hybrid_provider_when_key_is_configured()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQueryMindApplication();
        services.AddQueryMindInfrastructure(configureAi: o => o.OpenAI.ApiKey = "sk-test");
        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal("hybrid:openai", provider.GetRequiredService<IPlanExplanationProvider>().Name);
    }
}
