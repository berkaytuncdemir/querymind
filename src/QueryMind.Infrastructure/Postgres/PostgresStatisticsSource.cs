using Npgsql;
using NpgsqlTypes;
using QueryMind.Application.Abstractions;
using QueryMind.Domain.Common;
using QueryMind.Domain.Statistics;

namespace QueryMind.Infrastructure.Postgres;

/// <summary>
/// Reads the planner's view of the target database: <c>pg_class</c> (reltuples, relpages, relallvisible),
/// <c>pg_stats</c> (avg_width, n_distinct, null_frac, correlation) and valid plain B-tree indexes from <c>pg_index</c>.
/// </summary>
public sealed class PostgresStatisticsSource : IStatisticsSource
{
    /// <summary>Fallback width for variable-length columns that have never been analysed.</summary>
    public const int DefaultVariableWidth = 32;

    private const string TableSql = """
        SELECT c.oid, c.reltuples, c.relpages, c.relallvisible
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = $1 AND c.relname = $2 AND c.relkind IN ('r', 'p', 'm')
        """;

    private const string ColumnSql = """
        SELECT a.attname,
               COALESCE(s.avg_width, NULLIF(t.typlen, -1), NULLIF(t.typlen, -2), $4)::int AS avg_width,
               COALESCE(s.n_distinct, 0)::float8 AS n_distinct,
               COALESCE(s.null_frac, 0)::float8 AS null_frac,
               COALESCE(s.correlation, 0)::float8 AS correlation
        FROM pg_attribute a
        JOIN pg_type t ON t.oid = a.atttypid
        LEFT JOIN pg_stats s ON s.schemaname = $2 AND s.tablename = $3 AND s.attname = a.attname AND NOT s.inherited
        WHERE a.attrelid = $1 AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY a.attnum
        """;

    private const string IndexSql = """
        SELECT i.relname,
               ix.indisunique,
               ix.indnkeyatts::int,
               ARRAY(SELECT a.attname::text
                     FROM unnest(ix.indkey::int2[]) WITH ORDINALITY AS k(attnum, ord)
                     JOIN pg_attribute a ON a.attrelid = ix.indrelid AND a.attnum = k.attnum
                     ORDER BY k.ord) AS columns,
               ix.indnatts::int
        FROM pg_index ix
        JOIN pg_class i ON i.oid = ix.indexrelid
        JOIN pg_am am ON am.oid = i.relam
        WHERE ix.indrelid = $1
          AND ix.indisvalid
          AND am.amname = 'btree'
          AND ix.indexprs IS NULL
          AND ix.indpred IS NULL
        ORDER BY i.relname
        """;

    private readonly IPostgresConnectionFactory _connections;

    public PostgresStatisticsSource(IPostgresConnectionFactory connections)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    }

    public async Task<StatisticsCatalog> CollectAsync(IEnumerable<RelationName> relations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(relations);
        await using NpgsqlConnection connection = await _connections.OpenAsync(DatabaseRole.Target, cancellationToken).ConfigureAwait(false);
        var tables = new List<TableStatistics>();
        foreach (RelationName relation in relations.Distinct())
        {
            TableStatistics? table = await ReadTableAsync(connection, relation, cancellationToken).ConfigureAwait(false);
            if (table is not null)
            {
                tables.Add(table);
            }
        }

        return new StatisticsCatalog(tables);
    }

    internal static async Task<TableStatistics?> ReadTableAsync(NpgsqlConnection connection, RelationName relation, CancellationToken cancellationToken)
    {
        uint oid;
        double rowCount;
        long pages;
        long allVisible;
        await using (var command = new NpgsqlCommand(TableSql, connection))
        {
            command.Parameters.AddWithValue(relation.Schema);
            command.Parameters.AddWithValue(relation.Name);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            oid = reader.GetFieldValue<uint>(0);
            rowCount = Math.Max(0, reader.GetFloat(1));
            pages = Math.Max(0, reader.GetInt32(2));
            allVisible = Math.Max(0, reader.GetInt32(3));
        }

        var columns = new List<ColumnStatistics>();
        await using (var command = new NpgsqlCommand(ColumnSql, connection))
        {
            command.Parameters.Add(new NpgsqlParameter { Value = oid, NpgsqlDbType = NpgsqlDbType.Oid });
            command.Parameters.AddWithValue(relation.Schema);
            command.Parameters.AddWithValue(relation.Name);
            command.Parameters.AddWithValue(DefaultVariableWidth);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                int width = Math.Max(1, reader.GetInt32(1));
                double distinct = reader.GetDouble(2);
                if (distinct == 0 || distinct < -1)
                {
                    distinct = ColumnStatistics.DefaultDistinctValues;
                }

                columns.Add(new ColumnStatistics(
                    reader.GetString(0),
                    width,
                    distinct,
                    Math.Clamp(reader.GetDouble(3), 0, 1),
                    Math.Clamp(reader.GetDouble(4), -1, 1)));
            }
        }

        var indexes = new List<ExistingIndex>();
        await using (var command = new NpgsqlCommand(IndexSql, connection))
        {
            command.Parameters.Add(new NpgsqlParameter { Value = oid, NpgsqlDbType = NpgsqlDbType.Oid });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string[] all = reader.GetFieldValue<string[]>(3);
                int keyCount = reader.GetInt32(2);
                if (all.Length != reader.GetInt32(4) || keyCount < 1 || keyCount > all.Length)
                {
                    continue;
                }

                indexes.Add(new ExistingIndex(reader.GetString(0), all[..keyCount], all[keyCount..], reader.GetBoolean(1)));
            }
        }

        double allVisibleFraction = pages == 0 ? 0 : Math.Clamp((double)allVisible / pages, 0, 1);
        return new TableStatistics(relation, rowCount, pages, columns, indexes, allVisibleFraction);
    }
}
