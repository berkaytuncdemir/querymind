using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using QueryMind.Application.Abstractions;

namespace QueryMind.Infrastructure.Persistence;

/// <summary>Stores report history in a local SQLite file (schema created on first use).</summary>
public sealed class SqliteReportStore : IReportStore, IDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS reports (
            id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            created_at TEXT NOT NULL,
            title TEXT NOT NULL,
            payload TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_reports_kind_created ON reports (kind, created_at DESC);
        CREATE INDEX IF NOT EXISTS ix_reports_created ON reports (created_at DESC);
        """;

    private readonly string _connectionString;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteReportStore(IOptions<DatabaseOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string path = options.Value.HistoryDatabasePath;
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
    }

    public void Dispose() => _initLock.Dispose();

    public async Task SaveAsync(StoredReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        await using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO reports (id, kind, created_at, title, payload) VALUES ($id, $kind, $created, $title, $payload)
            ON CONFLICT (id) DO UPDATE SET kind = excluded.kind, created_at = excluded.created_at, title = excluded.title, payload = excluded.payload
            """;
        command.Parameters.AddWithValue("$id", report.Id.ToString("D"));
        command.Parameters.AddWithValue("$kind", report.Kind.ToString());
        command.Parameters.AddWithValue("$created", report.CreatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$title", report.Title);
        command.Parameters.AddWithValue("$payload", report.PayloadJson);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<StoredReport?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, kind, created_at, title, payload FROM reports WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<StoredReport>> ListAsync(ReportKind? kind, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = kind is null
            ? "SELECT id, kind, created_at, title, payload FROM reports ORDER BY created_at DESC LIMIT $limit"
            : "SELECT id, kind, created_at, title, payload FROM reports WHERE kind = $kind ORDER BY created_at DESC LIMIT $limit";
        command.Parameters.AddWithValue("$limit", limit);
        if (kind is not null)
        {
            command.Parameters.AddWithValue("$kind", kind.Value.ToString());
        }

        var reports = new List<StoredReport>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            reports.Add(Read(reader));
        }

        return reports;
    }

    private static StoredReport Read(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)),
        Enum.Parse<ReportKind>(reader.GetString(1)),
        DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        reader.GetString(3),
        reader.GetString(4));

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await EnsureSchemaAsync(connection, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task EnsureSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialized)
            {
                await using SqliteCommand command = connection.CreateCommand();
                command.CommandText = Schema;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }
        }
        finally
        {
            _initLock.Release();
        }
    }
}
