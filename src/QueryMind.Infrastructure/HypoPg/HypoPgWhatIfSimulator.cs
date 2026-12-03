using System.Diagnostics;
using Npgsql;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Plans;
using QueryMind.Application.Simulation;
using QueryMind.Domain.Common;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;
using QueryMind.Infrastructure.Postgres;

namespace QueryMind.Infrastructure.HypoPg;

/// <summary>
/// What-if analysis with the real PostgreSQL planner through HypoPG. Hypothetical indexes live only in the
/// memory of the backend that created them, therefore the whole simulation runs on one dedicated connection and
/// always ends with <c>hypopg_reset()</c>.
/// </summary>
public sealed class HypoPgWhatIfSimulator : IWhatIfSimulator
{
    private readonly IPostgresConnectionFactory _connections;
    private readonly ExplainJsonParser _parser;

    public HypoPgWhatIfSimulator(IPostgresConnectionFactory connections, ExplainJsonParser parser)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
    }

    public async Task<WhatIfSimulationReport> SimulateAsync(
        WhatIfSimulationRequest request,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();
        await using NpgsqlConnection connection = await _connections.OpenAsync(DatabaseRole.Target, cancellationToken).ConfigureAwait(false);
        string version = await GetHypoPgVersionAsync(connection, cancellationToken).ConfigureAwait(false)
            ?? throw new DatabaseUnavailableException("The hypopg extension is not installed in the target database (CREATE EXTENSION hypopg).");

        progress?.Report(OperationProgress.Create(0, "prepare", $"HypoPG {version} ready"));
        IReadOnlyList<IndexCandidate> candidates = request.Candidates;
        IReadOnlyList<SimulationQuery> queries = request.Queries;
        int remaining;
        var baseline = new Dictionary<string, PlanSnapshot>(StringComparer.Ordinal);
        var combined = new Dictionary<string, PlanSnapshot>(StringComparer.Ordinal);
        var hypothetical = new List<HypotheticalIndex>();
        var isolated = new Dictionary<IndexCandidate, double>();
        try
        {
            await ResetAsync(connection, cancellationToken).ConfigureAwait(false);

            var baselineScope = new ProgressScope(progress, 0, 30);
            for (int i = 0; i < queries.Count; i++)
            {
                baselineScope.Report(i, queries.Count, "baseline", $"Planning {queries[i].Id} without new indexes");
                baseline[queries[i].Id] = await PlanAsync(connection, queries[i], cancellationToken).ConfigureAwait(false);
            }

            var createScope = new ProgressScope(progress, 30, 35);
            for (int i = 0; i < candidates.Count; i++)
            {
                createScope.Report(i, candidates.Count, "create-hypothetical", $"hypopg_create_index {candidates[i].Name}");
                hypothetical.Add(await CreateAsync(connection, candidates[i], cancellationToken).ConfigureAwait(false));
            }

            var combinedScope = new ProgressScope(progress, 35, 65);
            for (int i = 0; i < queries.Count; i++)
            {
                combinedScope.Report(i, queries.Count, "what-if", $"Planning {queries[i].Id} with {candidates.Count} hypothetical index(es)");
                combined[queries[i].Id] = await PlanAsync(connection, queries[i], cancellationToken).ConfigureAwait(false);
            }

            var isolatedScope = new ProgressScope(progress, 65, 98);
            for (int i = 0; i < candidates.Count; i++)
            {
                IndexCandidate candidate = candidates[i];
                isolatedScope.Report(i, candidates.Count, "isolate", $"Isolated benefit of {candidate.Name}");
                await ResetAsync(connection, cancellationToken).ConfigureAwait(false);
                await CreateAsync(connection, candidate, cancellationToken).ConfigureAwait(false);
                double reduction = 0;
                foreach (SimulationQuery query in queries)
                {
                    if (!baseline[query.Id].Relations.Contains(candidate.Relation))
                    {
                        continue;
                    }

                    PlanSnapshot alone = await PlanAsync(connection, query, cancellationToken).ConfigureAwait(false);
                    reduction += query.Frequency * (baseline[query.Id].TotalCost - alone.TotalCost);
                }

                isolated[candidate] = reduction;
            }
        }
        finally
        {
            await ResetAsync(connection, CancellationToken.None).ConfigureAwait(false);
            remaining = await CountHypotheticalAsync(connection, CancellationToken.None).ConfigureAwait(false);
        }

        var nameToCandidate = hypothetical.ToDictionary(h => h.Name, h => h.Candidate, StringComparer.Ordinal);
        var queryResults = new List<QuerySimulationResult>(queries.Count);
        var usage = candidates.ToDictionary(c => c, _ => new List<string>());
        foreach (SimulationQuery query in queries)
        {
            PlanSnapshot before = baseline[query.Id];
            PlanSnapshot after = combined[query.Id];
            List<IndexCandidate> used = after.IndexNames
                .Where(nameToCandidate.ContainsKey)
                .Select(n => nameToCandidate[n])
                .Distinct()
                .ToList();
            foreach (IndexCandidate candidate in used)
            {
                usage[candidate].Add(query.Id);
            }

            queryResults.Add(new QuerySimulationResult(
                query.Id,
                query.Frequency,
                before.TotalCost,
                after.TotalCost,
                used.Select(c => c.CanonicalKey).ToList(),
                before.GenericPlan,
                before.Json,
                after.Json));
        }

        List<HypotheticalIndexResult> indexResults = hypothetical
            .Select(h => new HypotheticalIndexResult(h.Candidate, h.Name, h.SizeBytes, usage[h.Candidate], isolated.GetValueOrDefault(h.Candidate)))
            .ToList();

        progress?.Report(OperationProgress.Create(100, "completed", $"Simulation finished, {remaining} hypothetical index(es) left"));
        return new WhatIfSimulationReport(version, queryResults, indexResults, remaining, stopwatch.Elapsed);
    }

    internal static async Task<string?> GetHypoPgVersionAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT extversion FROM pg_extension WHERE extname = 'hypopg'", connection);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    internal static async Task ResetAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT hypopg_reset()", connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<int> CountHypotheticalAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT count(*)::int FROM hypopg()", connection);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
    }

    private static async Task<HypotheticalIndex> CreateAsync(NpgsqlConnection connection, IndexCandidate candidate, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT h.indexrelid, h.indexname, hypopg_relation_size(h.indexrelid) FROM hypopg_create_index($1) AS h",
            connection);
        command.Parameters.AddWithValue(candidate.ToCreateIndexSql());
        try
        {
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new QueryExecutionException($"HypoPG did not create {candidate}.");
            }

            return new HypotheticalIndex(candidate, reader.GetString(1), reader.GetInt64(2));
        }
        catch (PostgresException ex)
        {
            throw new QueryExecutionException($"HypoPG rejected {candidate}: {ex.MessageText}", ex);
        }
    }

    private async Task<PlanSnapshot> PlanAsync(NpgsqlConnection connection, SimulationQuery query, CancellationToken cancellationToken)
    {
        string json;
        try
        {
            json = await PostgresExplain.ExplainAsync(connection, query.Sql, analyze: false, statementTimeout: null, cancellationToken).ConfigureAwait(false);
        }
        catch (QueryExecutionException ex)
        {
            throw new QueryExecutionException(query.Id, ex.Message, ex);
        }

        QueryPlan plan = _parser.Parse(json);
        var relations = new HashSet<RelationName>(plan.ReferencedRelations());
        var indexNames = new HashSet<string>(
            plan.Nodes.Where(n => n.IndexName is not null).Select(n => n.IndexName!),
            StringComparer.Ordinal);
        return new PlanSnapshot(json, plan.Root.Estimate.TotalCost, relations, indexNames, PostgresExplain.HasParameters(query.Sql));
    }

    private sealed record HypotheticalIndex(IndexCandidate Candidate, string Name, long SizeBytes);

    private sealed record PlanSnapshot(string Json, double TotalCost, HashSet<RelationName> Relations, HashSet<string> IndexNames, bool GenericPlan);
}
