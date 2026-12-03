using Npgsql;
using QueryMind.Application.Abstractions;

namespace QueryMind.Infrastructure.Postgres;

/// <summary>Captures plans from the target database.</summary>
public sealed class PostgresPlanSource : IPlanSource
{
    private readonly IPostgresConnectionFactory _connections;

    public PostgresPlanSource(IPostgresConnectionFactory connections)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    }

    public async Task<string> ExplainAsync(string sql, bool analyze, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        await using NpgsqlConnection connection = await _connections.OpenAsync(DatabaseRole.Target, cancellationToken).ConfigureAwait(false);
        return await PostgresExplain.ExplainAsync(connection, sql, analyze, statementTimeout: null, cancellationToken).ConfigureAwait(false);
    }
}
