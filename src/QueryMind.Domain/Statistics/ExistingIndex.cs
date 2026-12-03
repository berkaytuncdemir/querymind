using QueryMind.Domain.Common;

namespace QueryMind.Domain.Statistics;

/// <summary>A B-tree index that already exists on a table.</summary>
public sealed record ExistingIndex
{
    public ExistingIndex(string name, IReadOnlyList<string> keyColumns, IReadOnlyList<string>? includeColumns = null, bool isUnique = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("Index name must not be empty.");
        }

        ArgumentNullException.ThrowIfNull(keyColumns);
        if (keyColumns.Count == 0)
        {
            throw new DomainException($"Index '{name}' must have at least one key column.");
        }

        Name = name;
        KeyColumns = keyColumns;
        IncludeColumns = includeColumns ?? Array.Empty<string>();
        IsUnique = isUnique;
    }

    public string Name { get; }

    public IReadOnlyList<string> KeyColumns { get; }

    public IReadOnlyList<string> IncludeColumns { get; }

    public bool IsUnique { get; }

    public IEnumerable<string> AllColumns => KeyColumns.Concat(IncludeColumns);
}
