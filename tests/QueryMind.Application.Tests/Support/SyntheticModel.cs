using QueryMind.Application.Costing;
using QueryMind.Application.Indexing;
using QueryMind.Application.Selection;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Costing;
using QueryMind.Domain.Indexing;
using QueryMind.Domain.Plans;
using QueryMind.Domain.Workloads;

namespace QueryMind.Application.Tests.Support;

/// <summary>Builds cost models with hand-picked benefits, sizes and write costs.</summary>
internal sealed class SyntheticModel
{
    public const long PageSize = IndexSizeEstimator.BlockSize;

    private readonly List<(long Pages, double InsertCost, string[] Columns)> _candidates = new();
    private readonly List<(string QueryId, double Baseline, Dictionary<int, double> Benefits)> _accesses = new();
    private readonly List<WriteProfile> _writes = new();

    public int AddCandidate(long pages, double insertCost = 0, params string[] columns)
    {
        int index = _candidates.Count;
        _candidates.Add((pages, insertCost, columns.Length == 0 ? new[] { "c" + index } : columns));
        return index;
    }

    public SyntheticModel AddAccess(string queryId, double baseline, params (int Candidate, double Benefit)[] benefits)
    {
        _accesses.Add((queryId, baseline, benefits.ToDictionary(b => b.Candidate, b => b.Benefit)));
        return this;
    }

    public SyntheticModel AddWrite(string queryId, StatementKind kind, double frequency, IReadOnlyList<string>? updatedColumns = null, params MaintainedIndex[] existing)
    {
        _writes.Add(new WriteProfile(queryId, kind, TestCatalog.Orders, frequency, 1, updatedColumns, existing));
        return this;
    }

    public WorkloadCostModel Build()
    {
        var profiles = _candidates
            .Select((c, i) => new CandidateProfile(
                i,
                new IndexCandidate(TestCatalog.Orders, c.Columns.Select(col => new IndexKeyColumn(col))),
                new IndexSizeEstimate(c.Pages, c.Pages, 1, 100, 24),
                CandidateOrigin.EqualityFilter,
                Array.Empty<string>()))
            .ToList();
        var maintenance = _candidates
            .Select(c => new MaintainedIndex(new IndexMaintenanceCost(c.InsertCost, 0), c.Columns))
            .ToList();
        var rows = _accesses
            .Select((a, i) => new AccessBenefitRow(
                new ScanAccess(a.QueryId, i, TestCatalog.Orders, "orders", PlanOperatorKind.SeqScan, Array.Empty<ColumnPredicate>(), a.Baseline, 1, 1),
                1,
                a.Benefits.ToDictionary(b => b.Key, b => new AccessCostEstimate(AccessPath.IndexScan, a.Baseline, a.Baseline - b.Value, 0.01, 1))))
            .ToList();
        var baselines = _accesses
            .GroupBy(a => a.QueryId)
            .Select(g => new QueryBaseline(g.Key, StatementKind.Select, 1, g.Sum(a => a.Baseline)))
            .Concat(_writes.Select(w => new QueryBaseline(w.QueryId, w.Kind, w.Frequency, 0)))
            .ToList();
        return new WorkloadCostModel(profiles, rows, _writes, baselines, maintenance, new WritePenaltyModel(PlannerCostParameters.Default, WriteCostParameters.Default));
    }

    /// <summary>Each candidate serves its own query, so the objective is additive.</summary>
    public static WorkloadCostModel Additive(IReadOnlyList<(long Pages, double Value)> items)
    {
        var model = new SyntheticModel();
        foreach ((long pages, double value) in items)
        {
            int index = model.AddCandidate(pages);
            model.AddAccess("q" + index, value, (index, value));
        }

        return model.Build();
    }

    public static List<(long Pages, double Value)> RandomItems(int seed, int count)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, count)
            .Select(_ => ((long)random.Next(1, 20), Math.Round(random.NextDouble() * 1000, 3)))
            .ToList();
    }
}
