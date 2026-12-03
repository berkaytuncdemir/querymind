using Npgsql;
using QueryMind.Application.Abstractions;

namespace QueryMind.Infrastructure.Postgres;

/// <summary>Reports connectivity, server version and HypoPG availability of the target and shadow databases.</summary>
public sealed class DatabaseStatusProbe : IDatabaseStatusProbe
{
    private const string ProbeSql = """
        SELECT current_database(), current_setting('server_version'),
               (SELECT extversion FROM pg_extension WHERE extname = 'hypopg')
        """;

    private readonly IPostgresConnectionFactory _connections;

    public DatabaseStatusProbe(IPostgresConnectionFactory connections)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    }

    public async Task<IReadOnlyList<DatabaseStatus>> ProbeAsync(CancellationToken cancellationToken)
    {
        var result = new List<DatabaseStatus>(2);
        foreach (DatabaseRole role in Enum.GetValues<DatabaseRole>())
        {
            result.Add(await ProbeAsync(role, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    private async Task<DatabaseStatus> ProbeAsync(DatabaseRole role, CancellationToken cancellationToken)
    {
        string name = role.ToString().ToLowerInvariant();
        if (!_connections.IsConfigured(role))
        {
            return new DatabaseStatus(name, Configured: false, Reachable: false, null, null, null, null);
        }

        try
        {
            await using NpgsqlConnection connection = await _connections.OpenAsync(role, cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(ProbeSql, connection);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            return new DatabaseStatus(
                name,
                Configured: true,
                Reachable: true,
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                null);
        }
        catch (Exception ex) when (ex is DatabaseUnavailableException or NpgsqlException)
        {
            return new DatabaseStatus(name, Configured: true, Reachable: false, null, null, null, ex.Message);
        }
    }
}
