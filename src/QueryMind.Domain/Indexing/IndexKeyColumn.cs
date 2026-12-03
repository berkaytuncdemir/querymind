namespace QueryMind.Domain.Indexing;

public enum SortDirection
{
    Ascending,
    Descending,
}

/// <summary>A key column of a B-tree index.</summary>
public sealed record IndexKeyColumn(string Column, SortDirection Direction = SortDirection.Ascending)
{
    public IndexKeyColumn Reverse()
        => this with { Direction = Direction == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending };
}
