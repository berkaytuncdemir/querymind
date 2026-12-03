using System.Globalization;
using System.Text.Json;
using Npgsql;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Parsing;

namespace QueryMind.Infrastructure.Postgres;

/// <summary>Runs EXPLAIN variants on an open connection.</summary>
internal static class PostgresExplain
{
    /// <summary>True when the statement contains positional parameters (<c>$1</c>, <c>$2</c>, …).</summary>
    public static bool HasParameters(string sql) => ParameterCount(sql) > 0;

    /// <summary>Highest positional parameter number referenced by the statement (0 when none).</summary>
    public static int ParameterCount(string sql)
    {
        try
        {
            return SqlTokenizer.Tokenize(sql)
                .Where(t => t.Kind == SqlTokenKind.Parameter)
                .Select(t => int.TryParse(t.Text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max();
        }
        catch (SqlSyntaxException)
        {
            return 0;
        }
    }

    public static string ExplainOptions(bool analyze) => analyze ? "ANALYZE, BUFFERS, VERBOSE, FORMAT JSON" : "VERBOSE, FORMAT JSON";

    /// <summary>
    /// Returns the EXPLAIN JSON document. ANALYZE runs inside a transaction that is always rolled back, so data
    /// modifying statements leave no trace. Parameterised statements are prepared and explained with
    /// <c>plan_cache_mode = force_generic_plan</c>: the planner then ignores parameter values, exactly like
    /// <c>EXPLAIN (GENERIC_PLAN)</c> but on every supported PostgreSQL version and over the extended protocol.
    /// </summary>
    public static async Task<string> ExplainAsync(NpgsqlConnection connection, string sql, bool analyze, TimeSpan? statementTimeout, CancellationToken cancellationToken)
    {
        int parameters = ParameterCount(sql);
        if (parameters > 0 && analyze)
        {
            throw new QueryExecutionException("Parameterised statements ($1, $2, …) cannot be executed; supply literal values to measure them.");
        }

        string? prepared = null;
        try
        {
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (statementTimeout is TimeSpan timeout)
                {
                    await ExecuteAsync(connection, transaction, $"SET LOCAL statement_timeout = {(long)timeout.TotalMilliseconds}", cancellationToken).ConfigureAwait(false);
                }

                string explain;
                if (parameters > 0)
                {
                    prepared = "qm_generic_" + Guid.NewGuid().ToString("N");
                    await ExecuteAsync(connection, transaction, $"PREPARE {prepared} AS {StripTerminator(sql)}", cancellationToken).ConfigureAwait(false);
                    await ExecuteAsync(connection, transaction, "SET LOCAL plan_cache_mode = force_generic_plan", cancellationToken).ConfigureAwait(false);
                    string nulls = string.Join(", ", Enumerable.Repeat("NULL", parameters));
                    explain = $"EXPLAIN ({ExplainOptions(analyze: false)}) EXECUTE {prepared}({nulls})";
                }
                else
                {
                    explain = $"EXPLAIN ({ExplainOptions(analyze)}) {StripTerminator(sql)}";
                }

                await using var command = new NpgsqlCommand(explain, connection, transaction);
                object? result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    string text => text,
                    JsonDocument document => document.RootElement.GetRawText(),
                    _ => throw new QueryExecutionException("EXPLAIN returned no plan."),
                };
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (PostgresException ex)
        {
            throw new QueryExecutionException($"PostgreSQL rejected the statement: {ex.MessageText}", ex);
        }
        finally
        {
            if (prepared is not null && connection.State == System.Data.ConnectionState.Open)
            {
                await using var deallocate = new NpgsqlCommand($"DEALLOCATE {prepared}", connection);
                await deallocate.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string StripTerminator(string sql)
    {
        string trimmed = sql.Trim();
        while (trimmed.EndsWith(';'))
        {
            trimmed = trimmed[..^1].TrimEnd();
        }

        return trimmed;
    }
}
