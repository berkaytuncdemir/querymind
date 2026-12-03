using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using QueryMind.Application;
using QueryMind.Infrastructure;

namespace QueryMind.IntegrationTests;

/// <summary>
/// Creates a disposable target + shadow database pair (with HypoPG in the target) on the PostgreSQL server given by
/// the <c>QUERYMIND_TEST_POSTGRES</c> environment variable, seeds identical data into both and drops them afterwards.
/// When the variable is not set every test using the fixture is skipped.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvironmentVariable = "QUERYMIND_TEST_POSTGRES";

    public const int CustomerCount = 20_000;

    public const int OrderCount = 300_000;

    private const string SeedSql = """
        CREATE TABLE customers (
            id integer PRIMARY KEY,
            name text NOT NULL,
            country text NOT NULL,
            created_at timestamptz NOT NULL
        );
        INSERT INTO customers
        SELECT g, 'customer ' || g, (ARRAY['TR', 'DE', 'US', 'GB', 'FR'])[1 + g % 5], timestamptz '2020-01-01' + g * interval '1 hour'
        FROM generate_series(1, 20000) AS g;

        CREATE TABLE orders (
            id bigint PRIMARY KEY,
            customer_id integer NOT NULL REFERENCES customers (id),
            status text NOT NULL,
            total numeric(12, 2) NOT NULL,
            created_at timestamptz NOT NULL
        );
        INSERT INTO orders
        SELECT g,
               1 + (g::bigint * 7919) % 20000,
               (ARRAY['new', 'paid', 'shipped', 'cancelled'])[1 + g % 4],
               (g % 100000) / 100.0,
               timestamptz '2024-01-01' + ((g::bigint * 104729) % 525600) * interval '1 minute'
        FROM generate_series(1, 300000) AS g;
        """;

    private string? _admin;

    public bool IsAvailable => _admin is not null;

    public string TargetConnectionString { get; private set; } = string.Empty;

    public string ShadowConnectionString { get; private set; } = string.Empty;

    public string TargetDatabase { get; private set; } = string.Empty;

    public string ShadowDatabase { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        _admin = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(_admin))
        {
            _admin = null;
            return;
        }

        string suffix = Guid.NewGuid().ToString("N")[..10];
        TargetDatabase = "qm_it_target_" + suffix;
        ShadowDatabase = "qm_it_shadow_" + suffix;
        await ExecuteAsync(_admin, $"CREATE DATABASE {TargetDatabase}").ConfigureAwait(false);
        await ExecuteAsync(_admin, $"CREATE DATABASE {ShadowDatabase}").ConfigureAwait(false);
        TargetConnectionString = WithDatabase(_admin, TargetDatabase);
        ShadowConnectionString = WithDatabase(_admin, ShadowDatabase);
        try
        {
            await ExecuteAsync(TargetConnectionString, "CREATE EXTENSION IF NOT EXISTS hypopg;\n" + SeedSql).ConfigureAwait(false);
            await ExecuteAsync(ShadowConnectionString, SeedSql).ConfigureAwait(false);
            foreach (string connection in new[] { TargetConnectionString, ShadowConnectionString })
            {
                // VACUUM cannot run inside a multi-statement batch.
                await ExecuteAsync(connection, "VACUUM ANALYZE customers").ConfigureAwait(false);
                await ExecuteAsync(connection, "VACUUM ANALYZE orders").ConfigureAwait(false);
            }
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        if (_admin is null)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await ExecuteAsync(_admin, $"DROP DATABASE IF EXISTS {TargetDatabase} WITH (FORCE)").ConfigureAwait(false);
        await ExecuteAsync(_admin, $"DROP DATABASE IF EXISTS {ShadowDatabase} WITH (FORCE)").ConfigureAwait(false);
    }

    public void SkipIfUnavailable() => Skip.IfNot(IsAvailable, $"Set {EnvironmentVariable} to a PostgreSQL 16 + hypopg admin connection string to run integration tests.");

    /// <summary>A service provider wired exactly like the API (application + infrastructure) against the test databases.</summary>
    public ServiceProvider CreateServices(string? historyPath = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddQueryMindApplication();
        services.AddQueryMindInfrastructure(o =>
        {
            o.TargetConnectionString = TargetConnectionString;
            o.ShadowConnectionString = ShadowConnectionString;
            o.HistoryDatabasePath = historyPath ?? Path.Combine(Path.GetTempPath(), $"qm-it-{Guid.NewGuid():N}.db");
        });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public async Task<T?> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        object? value = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return value is DBNull or null ? default : (T)value;
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static string WithDatabase(string connectionString, string database)
        => new NpgsqlConnectionStringBuilder(connectionString) { Database = database, Pooling = true }.ToString();
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
