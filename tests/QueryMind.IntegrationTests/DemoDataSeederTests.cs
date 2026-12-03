using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using QueryMind.Application;
using QueryMind.Application.Seeding;
using QueryMind.Domain.Common;
using QueryMind.Infrastructure;
using QueryMind.IntegrationTests.Support;

namespace QueryMind.IntegrationTests;

/// <summary>Runs the binary COPY seeder against its own disposable database pair (it drops and recreates tables).</summary>
public sealed class DemoDataSeederTests : IAsyncLifetime
{
    private readonly string? _admin = Environment.GetEnvironmentVariable(PostgresFixture.EnvironmentVariable);
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];
    private string _target = string.Empty;
    private string _shadow = string.Empty;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_admin))
        {
            return;
        }

        await PostgresFixture.ExecuteAsync(_admin, $"CREATE DATABASE qm_seed_target_{_suffix}");
        await PostgresFixture.ExecuteAsync(_admin, $"CREATE DATABASE qm_seed_shadow_{_suffix}");
        _target = new NpgsqlConnectionStringBuilder(_admin) { Database = $"qm_seed_target_{_suffix}" }.ToString();
        _shadow = new NpgsqlConnectionStringBuilder(_admin) { Database = $"qm_seed_shadow_{_suffix}" }.ToString();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_admin))
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await PostgresFixture.ExecuteAsync(_admin, $"DROP DATABASE IF EXISTS qm_seed_target_{_suffix} WITH (FORCE)");
        await PostgresFixture.ExecuteAsync(_admin, $"DROP DATABASE IF EXISTS qm_seed_shadow_{_suffix} WITH (FORCE)");
    }

    [SkippableFact]
    public async Task Seeds_identical_skewed_data_into_target_and_shadow_with_binary_copy()
    {
        Skip.If(string.IsNullOrWhiteSpace(_admin), $"Set {PostgresFixture.EnvironmentVariable} to run integration tests.");
        await using ServiceProvider services = CreateServices();
        IDemoDataSeeder seeder = services.GetRequiredService<IDemoDataSeeder>();
        var progress = new RecordingProgress();

        Assert.False(await seeder.IsSeededAsync(CancellationToken.None));
        DemoSeedReport report = await seeder.SeedAsync(new DemoSeedRequest(Scale: DemoDatasetSize.MinScale), progress, CancellationToken.None);

        DemoDatasetSize size = DemoDatasetSize.FromScale(DemoDatasetSize.MinScale);
        Assert.Equal(2, report.Databases.Count);
        Assert.True(await seeder.IsSeededAsync(CancellationToken.None));
        foreach (string connection in new[] { _target, _shadow })
        {
            Assert.Equal(size.Orders, await ScalarAsync<long>(connection, "SELECT count(*) FROM orders"));
            Assert.Equal(size.Customers, await ScalarAsync<long>(connection, "SELECT count(*) FROM customers"));
            Assert.Equal(0L, await ScalarAsync<long>(connection, "SELECT count(*) FROM orders o JOIN LATERAL (SELECT sum(quantity * unit_price) s FROM order_items i WHERE i.order_id = o.id) x ON true WHERE x.s <> o.total"));
            Assert.Equal(3L, await ScalarAsync<long>(connection, "SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND conrelid::regclass::text IN ('orders', 'order_items')"));
            Assert.True(await ScalarAsync<float>(connection, "SELECT reltuples FROM pg_class WHERE relname = 'orders'") > 0, "tables are analysed");
        }

        Assert.Equal(
            await ScalarAsync<string>(_target, "SELECT md5(string_agg(id || ':' || customer_id || ':' || total, ',' ORDER BY id)) FROM orders"),
            await ScalarAsync<string>(_shadow, "SELECT md5(string_agg(id || ':' || customer_id || ':' || total, ',' ORDER BY id)) FROM orders"));

        long topCustomerOrders = await ScalarAsync<long>(_target, "SELECT max(c) FROM (SELECT count(*) c FROM orders GROUP BY customer_id) x");
        Assert.True(topCustomerOrders > 100 * size.Orders / size.Customers, "customer activity is Zipf-skewed");

        // The identity was advanced past the copied ids, so the write-heavy template's INSERT works.
        await PostgresFixture.ExecuteAsync(_target, "INSERT INTO event_log (tenant_id, event_type, payload, created_at) VALUES (17, 'click', '{}', now())");

        double[] percents = progress.Reports.Select(r => r.Percent).ToArray();
        Assert.Contains(progress.Reports, r => r.Stage == "copy");
        Assert.Equal(100, percents[^1]);
        Assert.Equal(report.TotalRows, report.Databases.Sum(d => d.Tables.Sum(t => t.Rows)));
    }

    [SkippableFact]
    public async Task Refuses_to_overwrite_existing_demo_tables_unless_replace_is_set()
    {
        Skip.If(string.IsNullOrWhiteSpace(_admin), $"Set {PostgresFixture.EnvironmentVariable} to run integration tests.");
        await using ServiceProvider services = CreateServices();
        IDemoDataSeeder seeder = services.GetRequiredService<IDemoDataSeeder>();
        var request = new DemoSeedRequest(Scale: DemoDatasetSize.MinScale, Replace: false, IncludeShadow: false);

        await seeder.SeedAsync(request, null, CancellationToken.None);
        await Assert.ThrowsAsync<DomainException>(() => seeder.SeedAsync(request, null, CancellationToken.None));
        DemoSeedReport replaced = await seeder.SeedAsync(request with { Replace = true }, null, CancellationToken.None);

        Assert.Single(replaced.Databases);
    }

    private ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddQueryMindApplication();
        services.AddQueryMindInfrastructure(o =>
        {
            o.TargetConnectionString = _target;
            o.ShadowConnectionString = _shadow;
            o.HistoryDatabasePath = Path.Combine(Path.GetTempPath(), $"qm-it-{Guid.NewGuid():N}.db");
        });
        return services.BuildServiceProvider();
    }

    private static async Task<T?> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        object? value = await command.ExecuteScalarAsync();
        return value is DBNull or null ? default : (T)value;
    }
}
