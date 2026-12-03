using System.Globalization;
using System.Text;
using QueryMind.Domain.Common;

namespace QueryMind.Domain.Indexing;

/// <summary>
/// A hypothetical B-tree index. Instances are normalised so that logically identical indexes compare equal:
/// a B-tree can be scanned backwards, so an index whose first key is descending is stored with all
/// directions flipped (<c>(a DESC, b ASC)</c> ≡ <c>(a ASC, b DESC)</c>).
/// </summary>
public sealed class IndexCandidate : IEquatable<IndexCandidate>
{
    public const int MaxIdentifierLength = 63;

    public IndexCandidate(RelationName relation, IEnumerable<IndexKeyColumn> keyColumns, IEnumerable<string>? includeColumns = null)
    {
        Relation = relation ?? throw new ArgumentNullException(nameof(relation));
        ArgumentNullException.ThrowIfNull(keyColumns);
        List<IndexKeyColumn> keys = keyColumns.ToList();
        if (keys.Count == 0)
        {
            throw new DomainException("An index needs at least one key column.");
        }

        if (keys.Exists(k => string.IsNullOrWhiteSpace(k.Column)))
        {
            throw new DomainException("Index key column names must not be empty.");
        }

        if (keys.Select(k => k.Column).Distinct(StringComparer.Ordinal).Count() != keys.Count)
        {
            throw new DomainException("Index key columns must be distinct.");
        }

        if (keys[0].Direction == SortDirection.Descending)
        {
            keys = keys.ConvertAll(k => k.Reverse());
        }

        var keyNames = new HashSet<string>(keys.Select(k => k.Column), StringComparer.Ordinal);
        List<string> include = (includeColumns ?? Enumerable.Empty<string>())
            .Where(c => !keyNames.Contains(c))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        if (include.Exists(string.IsNullOrWhiteSpace))
        {
            throw new DomainException("INCLUDE column names must not be empty.");
        }

        KeyColumns = keys;
        IncludeColumns = include;
        CanonicalKey = BuildCanonicalKey();
        Name = BuildName();
    }

    public RelationName Relation { get; }

    public IReadOnlyList<IndexKeyColumn> KeyColumns { get; }

    public IReadOnlyList<string> IncludeColumns { get; }

    /// <summary>Stable textual identity, e.g. <c>public.orders(customer_id ASC,created_at DESC) INCLUDE (total)</c>.</summary>
    public string CanonicalKey { get; }

    /// <summary>Deterministic index name, at most 63 bytes (PostgreSQL NAMEDATALEN - 1).</summary>
    public string Name { get; }

    public IEnumerable<string> AllColumns => KeyColumns.Select(k => k.Column).Concat(IncludeColumns);

    public bool ContainsColumn(string column) => AllColumns.Contains(column, StringComparer.Ordinal);

    /// <summary>True when every column in <paramref name="columns"/> is stored in the index (index-only scan possible).</summary>
    public bool Covers(IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var stored = new HashSet<string>(AllColumns, StringComparer.Ordinal);
        return columns.All(stored.Contains);
    }

    /// <summary>True when the key columns of this index are a leading prefix of <paramref name="keyColumns"/>.</summary>
    public bool IsKeyPrefixOf(IReadOnlyList<string> keyColumns)
    {
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (KeyColumns.Count > keyColumns.Count)
        {
            return false;
        }

        for (int i = 0; i < KeyColumns.Count; i++)
        {
            if (!string.Equals(KeyColumns[i].Column, keyColumns[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Index subsumption: true when this index can serve every access <paramref name="other"/> can, so building both
    /// only adds write and storage cost. That holds when both are on the same table, the key columns of
    /// <paramref name="other"/> (with their directions) are a leading prefix of this index's keys, and every column
    /// <paramref name="other"/> stores (keys and INCLUDE) is stored here too. Examples: <c>(a) INCLUDE (b)</c> and
    /// <c>(a, b)</c> both subsume <c>(a)</c>; <c>(a, b)</c> subsumes <c>(a) INCLUDE (b)</c>; <c>(b, a)</c> subsumes
    /// neither, because <c>a</c> is not its leading key. An index never subsumes itself.
    /// </summary>
    public bool Subsumes(IndexCandidate other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Equals(other) || !Relation.Equals(other.Relation) || other.KeyColumns.Count > KeyColumns.Count)
        {
            return false;
        }

        // Both sides are normalised to an ascending first key, so a matching prefix must match direction for direction.
        for (int i = 0; i < other.KeyColumns.Count; i++)
        {
            if (!string.Equals(KeyColumns[i].Column, other.KeyColumns[i].Column, StringComparison.Ordinal)
                || KeyColumns[i].Direction != other.KeyColumns[i].Direction)
            {
                return false;
            }
        }

        return Covers(other.IncludeColumns);
    }

    public string ToCreateIndexSql(bool concurrently = false)
    {
        var sql = new StringBuilder("CREATE INDEX ");
        if (concurrently)
        {
            sql.Append("CONCURRENTLY ");
        }

        sql.Append(SqlIdentifier.Quote(Name)).Append(" ON ").Append(Relation.QualifiedName).Append(" USING btree (");
        sql.AppendJoin(", ", KeyColumns.Select(k => SqlIdentifier.Quote(k.Column) + (k.Direction == SortDirection.Descending ? " DESC" : string.Empty)));
        sql.Append(')');
        if (IncludeColumns.Count > 0)
        {
            sql.Append(" INCLUDE (").AppendJoin(", ", IncludeColumns.Select(SqlIdentifier.Quote)).Append(')');
        }

        return sql.ToString();
    }

    /// <summary>The HypoPG call that registers this index as hypothetical (no disk I/O, session local).</summary>
    public string ToHypotheticalIndexSql()
        => "SELECT indexrelid, indexname FROM hypopg_create_index('" + ToCreateIndexSql().Replace("'", "''", StringComparison.Ordinal) + "')";

    public bool Equals(IndexCandidate? other) => other is not null && string.Equals(CanonicalKey, other.CanonicalKey, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as IndexCandidate);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(CanonicalKey);

    public override string ToString() => CanonicalKey;

    private string BuildCanonicalKey()
    {
        var key = new StringBuilder(Relation.QualifiedName).Append('(');
        key.AppendJoin(",", KeyColumns.Select(k => SqlIdentifier.Quote(k.Column) + (k.Direction == SortDirection.Descending ? " DESC" : " ASC")));
        key.Append(')');
        if (IncludeColumns.Count > 0)
        {
            key.Append(" INCLUDE (").AppendJoin(",", IncludeColumns.Select(SqlIdentifier.Quote)).Append(')');
        }

        return key.ToString();
    }

    private string BuildName()
    {
        string hash = Fnv1a32(CanonicalKey).ToString("x8", CultureInfo.InvariantCulture);
        var name = new StringBuilder("qm_").Append(Sanitize(Relation.Name));
        foreach (IndexKeyColumn key in KeyColumns)
        {
            name.Append('_').Append(Sanitize(key.Column));
        }

        if (IncludeColumns.Count > 0)
        {
            name.Append("_cov");
        }

        int maxPrefix = MaxIdentifierLength - hash.Length - 1;
        string prefix = name.Length > maxPrefix ? name.ToString(0, maxPrefix) : name.ToString();
        return prefix + "_" + hash;
    }

    private static string Sanitize(string identifier)
    {
        var builder = new StringBuilder(identifier.Length);
        foreach (char c in identifier.ToLowerInvariant())
        {
            builder.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '_');
        }

        return builder.ToString();
    }

    private static uint Fnv1a32(string text)
    {
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 16777619;
        }

        return hash;
    }
}
