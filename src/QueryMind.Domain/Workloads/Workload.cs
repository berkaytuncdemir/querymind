using QueryMind.Domain.Common;

namespace QueryMind.Domain.Workloads;

/// <summary>A set of statements that together describe how an application uses the database.</summary>
public sealed class Workload
{
    public Workload(IEnumerable<WorkloadQuery> queries)
    {
        ArgumentNullException.ThrowIfNull(queries);
        Queries = queries.ToList();
        if (Queries.Count == 0)
        {
            throw new DomainException("A workload must contain at least one query.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorkloadQuery query in Queries)
        {
            if (!ids.Add(query.Id))
            {
                throw new DomainException($"Duplicate workload query id '{query.Id}'.");
            }
        }
    }

    public IReadOnlyList<WorkloadQuery> Queries { get; }

    public IEnumerable<WorkloadQuery> Reads => Queries.Where(q => !q.IsWrite);

    public IEnumerable<WorkloadQuery> Writes => Queries.Where(q => q.IsWrite);

    /// <summary>Fraction of executions that modify data, in [0, 1].</summary>
    public double WriteRatio
    {
        get
        {
            double total = Queries.Sum(q => q.Frequency);
            return Queries.Where(q => q.IsWrite).Sum(q => q.Frequency) / total;
        }
    }
}
