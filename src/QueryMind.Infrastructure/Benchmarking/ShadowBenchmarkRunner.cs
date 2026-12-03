using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Benchmarking;
using QueryMind.Application.Parsing;
using QueryMind.Application.Plans;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Workloads;
using QueryMind.Infrastructure.Postgres;

namespace QueryMind.Infrastructure.Benchmarking;

/// <summary>
/// Shadow benchmark: measures the workload with <c>EXPLAIN (ANALYZE, BUFFERS)</c> on the shadow database, builds the
/// indexes for real, measures again and drops every index it created — also on failure or cancellation.
/// Data-modifying statements are measured inside transactions that are rolled back, so the shadow data never changes.
/// </summary>
public sealed partial class ShadowBenchmarkRunner : IShadowBenchmarkRunner, IDisposable
{
    private readonly IPostgresConnectionFactory _connections;
    private readonly ExplainJsonParser _parser;
    private readonly SqlStatementInspector _inspector;
    private readonly ShadowBenchmarkOptions _options;
    private readonly ILogger<ShadowBenchmarkRunner> _logger;
    private readonly SemaphoreSlim _exclusive = new(1, 1);

    public ShadowBenchmarkRunner(
        IPostgresConnectionFactory connections,
        ExplainJsonParser parser,
        SqlStatementInspector inspector,
        IOptions<ShadowBenchmarkOptions> options,
        ILogger<ShadowBenchmarkRunner> logger)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ShadowBenchmarkReport> RunAsync(ShadowBenchmarkRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Benchmarks on the same shadow database must not overlap: they would distort each other's timings.
        await _exclusive.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunExclusiveAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _exclusive.Release();
        }
    }

    public void Dispose() => _exclusive.Dispose();

    private async Task<ShadowBenchmarkReport> RunExclusiveAsync(ShadowBenchmarkRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        await using NpgsqlConnection connection = await _connections.OpenAsync(DatabaseRole.Shadow, cancellationToken).ConfigureAwait(false);
        string database = connection.Database;
        var writes = new Dictionary<string, bool>(StringComparer.Ordinal);

        var validation = new ProgressScope(progress, 0, 5);
        for (int i = 0; i < request.Queries.Count; i++)
        {
            SimulationQuery query = request.Queries[i];
            validation.Report(i, request.Queries.Count, "validate", $"Validating {query.Id} on {database}");
            if (PostgresExplain.HasParameters(query.Sql))
            {
                throw new QueryExecutionException(query.Id, "Benchmarks execute statements; replace $n parameters with literal values.", new ArgumentException(query.Sql));
            }

            writes[query.Id] = Classify(query) != StatementKind.Select;
            await ExplainAsync(connection, query, analyze: false, cancellationToken).ConfigureAwait(false);
        }

        foreach (IndexCandidate index in request.Indexes)
        {
            if (await RelationOidAsync(connection, index.Relation.QualifiedName, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new QueryExecutionException($"Table {index.Relation} does not exist in the shadow database '{database}'. Clone the target first.");
            }
        }

        Dictionary<string, ExecutionMeasurement> before = await MeasureAllAsync(connection, request, new ProgressScope(progress, 5, 45), "measure-before", cancellationToken).ConfigureAwait(false);

        var built = new List<(IndexCandidate Candidate, string Name, long Size, double BuildMs, bool PreExisting)>();
        var dropped = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, ExecutionMeasurement> after;
        try
        {
            var build = new ProgressScope(progress, 45, 60);
            for (int i = 0; i < request.Indexes.Count; i++)
            {
                IndexCandidate index = request.Indexes[i];
                build.Report(i, request.Indexes.Count, "build-indexes", $"CREATE INDEX {index.Name}");
                built.Add(await BuildAsync(connection, index, cancellationToken).ConfigureAwait(false));
            }

            build.Report(request.Indexes.Count, request.Indexes.Count, "build-indexes", "Indexes built");
            after = await MeasureAllAsync(connection, request, new ProgressScope(progress, 60, 95), "measure-after", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            progress?.Report(OperationProgress.Create(95, "cleanup", "Dropping shadow indexes"));
            foreach (var index in built.Where(b => !b.PreExisting))
            {
                if (await DropAsync(connection, index.Candidate, CancellationToken.None).ConfigureAwait(false))
                {
                    dropped.Add(index.Name);
                }
            }
        }

        List<QueryBenchmarkResult> queries = request.Queries
            .Select(q => new QueryBenchmarkResult(q.Id, q.Frequency, writes[q.Id], before[q.Id], after[q.Id]))
            .ToList();
        List<BuiltIndexResult> indexes = built
            .Select(b => new BuiltIndexResult(b.Candidate, b.Name, b.Size, b.BuildMs, b.PreExisting, !b.PreExisting && dropped.Contains(b.Name)))
            .ToList();
        progress?.Report(OperationProgress.Create(100, "completed", "Shadow benchmark finished"));
        return new ShadowBenchmarkReport(database, request.Iterations, request.WarmupIterations, queries, indexes, stopwatch.Elapsed);
    }

    private StatementKind Classify(SimulationQuery query)
    {
        try
        {
            return _inspector.Inspect(query.Sql).Kind;
        }
        catch (SqlSyntaxException ex)
        {
            throw new QueryExecutionException(query.Id, ex.Message, ex);
        }
    }

    private async Task<Dictionary<string, ExecutionMeasurement>> MeasureAllAsync(
        NpgsqlConnection connection,
        ShadowBenchmarkRequest request,
        ProgressScope scope,
        string stage,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, ExecutionMeasurement>(StringComparer.Ordinal);
        int runsPerQuery = request.WarmupIterations + request.Iterations;
        int total = runsPerQuery * request.Queries.Count;
        int done = 0;
        foreach (SimulationQuery query in request.Queries)
        {
            var samples = new List<QueryPlan>(request.Iterations);
            string lastJson = string.Empty;
            for (int run = 0; run < runsPerQuery; run++)
            {
                bool warmup = run < request.WarmupIterations;
                scope.Report(done, total, stage, warmup
                    ? $"{query.Id}: warm-up {run + 1}/{request.WarmupIterations}"
                    : $"{query.Id}: iteration {run - request.WarmupIterations + 1}/{request.Iterations}");
                string json = await ExplainAsync(connection, query, analyze: true, cancellationToken).ConfigureAwait(false);
                if (!warmup)
                {
                    samples.Add(_parser.Parse(json));
                    lastJson = json;
                }

                done++;
            }

            result[query.Id] = Aggregate(samples, lastJson);
            scope.Report(done, total, stage, $"{query.Id}: median {result[query.Id].MedianExecutionMs:0.###} ms");
        }

        return result;
    }

    internal static ExecutionMeasurement Aggregate(IReadOnlyList<QueryPlan> samples, string planJson)
    {
        List<double> execution = samples.Select(s => s.TotalExecutionTimeMs ?? 0).ToList();
        List<double> planning = samples.Select(s => s.PlanningTimeMs ?? 0).ToList();
        List<string> indexes = samples[^1].Nodes
            .Where(n => n.IndexName is not null)
            .Select(n => n.IndexName!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new ExecutionMeasurement(
            Median(execution),
            execution.Min(),
            execution.Max(),
            Median(planning),
            (long)Median(samples.Select(s => (double)s.Root.Buffers.SharedHit).ToList()),
            (long)Median(samples.Select(s => (double)s.Root.Buffers.SharedRead).ToList()),
            samples[^1].Root.Estimate.TotalCost,
            indexes,
            planJson);
    }

    internal static double Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        values.Sort();
        int middle = values.Count / 2;
        return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private async Task<string> ExplainAsync(NpgsqlConnection connection, SimulationQuery query, bool analyze, CancellationToken cancellationToken)
    {
        try
        {
            return await PostgresExplain.ExplainAsync(connection, query.Sql, analyze, TimeSpan.FromSeconds(_options.StatementTimeoutSeconds), cancellationToken).ConfigureAwait(false);
        }
        catch (QueryExecutionException ex)
        {
            throw new QueryExecutionException(query.Id, ex.Message, ex);
        }
    }

    private async Task<(IndexCandidate Candidate, string Name, long Size, double BuildMs, bool PreExisting)> BuildAsync(
        NpgsqlConnection connection,
        IndexCandidate index,
        CancellationToken cancellationToken)
    {
        string qualified = QualifiedIndexName(index);
        if (await RelationOidAsync(connection, qualified, cancellationToken).ConfigureAwait(false) is not null)
        {
            LogPreExisting(_logger, index.Name);
            return (index, index.Name, await RelationSizeAsync(connection, qualified, cancellationToken).ConfigureAwait(false), 0, true);
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await using var timeout = new NpgsqlCommand($"SET statement_timeout = {_options.IndexBuildTimeoutSeconds * 1000L}", connection);
            await timeout.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await using var create = new NpgsqlCommand(index.ToCreateIndexSql(), connection) { CommandTimeout = 0 };
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex)
        {
            throw new QueryExecutionException($"Building {index} on the shadow database failed: {ex.MessageText}", ex);
        }
        finally
        {
            await using var reset = new NpgsqlCommand("RESET statement_timeout", connection);
            await reset.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }

        double buildMs = stopwatch.Elapsed.TotalMilliseconds;
        LogBuilt(_logger, index.Name, buildMs);
        return (index, index.Name, await RelationSizeAsync(connection, qualified, cancellationToken).ConfigureAwait(false), buildMs, false);
    }

    /// <summary>Drops an index created by the benchmark; falls back to a fresh connection when the current one is broken.</summary>
    private async Task<bool> DropAsync(NpgsqlConnection connection, IndexCandidate index, CancellationToken cancellationToken)
    {
        string qualified = QualifiedIndexName(index);
        try
        {
            return await DropOnAsync(connection, qualified, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            LogDropRetry(_logger, index.Name, ex);
            await using NpgsqlConnection fresh = await _connections.OpenAsync(DatabaseRole.Shadow, cancellationToken).ConfigureAwait(false);
            return await DropOnAsync(fresh, qualified, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> DropOnAsync(NpgsqlConnection connection, string qualified, CancellationToken cancellationToken)
    {
        await using (var drop = new NpgsqlCommand($"DROP INDEX IF EXISTS {qualified}", connection))
        {
            await drop.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return await RelationOidAsync(connection, qualified, cancellationToken).ConfigureAwait(false) is null;
    }

    private static string QualifiedIndexName(IndexCandidate index)
        => SqlIdentifier.Quote(index.Relation.Schema) + "." + SqlIdentifier.Quote(index.Name);

    private static async Task<uint?> RelationOidAsync(NpgsqlConnection connection, string qualifiedName, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass($1)::oid", connection);
        command.Parameters.AddWithValue(qualifiedName);
        object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is uint oid ? oid : null;
    }

    private static async Task<long> RelationSizeAsync(NpgsqlConnection connection, string qualifiedName, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT pg_relation_size(to_regclass($1))", connection);
        command.Parameters.AddWithValue(qualifiedName);
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Index {IndexName} already exists on the shadow database; it is measured but not dropped")]
    private static partial void LogPreExisting(ILogger logger, string indexName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Built shadow index {IndexName} in {BuildMs:0.0} ms")]
    private static partial void LogBuilt(ILogger logger, string indexName, double buildMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropping shadow index {IndexName} failed on the benchmark connection; retrying on a fresh connection")]
    private static partial void LogDropRetry(ILogger logger, string indexName, Exception exception);
}
