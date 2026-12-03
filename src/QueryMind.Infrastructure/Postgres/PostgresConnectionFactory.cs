using Microsoft.Extensions.Options;
using Npgsql;
using QueryMind.Application.Abstractions;

namespace QueryMind.Infrastructure.Postgres;

public enum DatabaseRole
{
    /// <summary>The analysed database: only read, EXPLAIN and HypoPG (session-local) are used.</summary>
    Target,

    /// <summary>Isolated copy where indexes are physically built and benchmarked.</summary>
    Shadow,
}

public interface IPostgresConnectionFactory
{
    bool IsConfigured(DatabaseRole role);

    /// <summary>Opens a pooled connection; throws <see cref="DatabaseUnavailableException"/> when not configured or unreachable.</summary>
    Task<NpgsqlConnection> OpenAsync(DatabaseRole role, CancellationToken cancellationToken);
}

/// <summary>One <see cref="NpgsqlDataSource"/> (connection pool) per configured database role.</summary>
public sealed class PostgresConnectionFactory : IPostgresConnectionFactory, IAsyncDisposable, IDisposable
{
    private readonly NpgsqlDataSource? _target;
    private readonly NpgsqlDataSource? _shadow;

    public PostgresConnectionFactory(IOptions<DatabaseOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        DatabaseOptions value = options.Value;
        _target = Create(value.TargetConnectionString, "querymind-target");
        _shadow = Create(value.ShadowConnectionString, "querymind-shadow");
    }

    public bool IsConfigured(DatabaseRole role) => Source(role) is not null;

    public async Task<NpgsqlConnection> OpenAsync(DatabaseRole role, CancellationToken cancellationToken)
    {
        NpgsqlDataSource source = Source(role)
            ?? throw new DatabaseUnavailableException($"The {Describe(role)} database is not configured (QueryMind:Database:{role}ConnectionString).");
        try
        {
            return await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException ex)
        {
            throw new DatabaseUnavailableException($"The {Describe(role)} database is unreachable: {ex.Message}", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_target is not null)
        {
            await _target.DisposeAsync().ConfigureAwait(false);
        }

        if (_shadow is not null)
        {
            await _shadow.DisposeAsync().ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _target?.Dispose();
        _shadow?.Dispose();
    }

    private static string Describe(DatabaseRole role) => role == DatabaseRole.Target ? "target" : "shadow";

    private static NpgsqlDataSource? Create(string? connectionString, string applicationName)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrEmpty(builder.ApplicationName))
        {
            builder.ApplicationName = applicationName;
        }

        return NpgsqlDataSource.Create(builder);
    }

    private NpgsqlDataSource? Source(DatabaseRole role) => role == DatabaseRole.Target ? _target : _shadow;
}
