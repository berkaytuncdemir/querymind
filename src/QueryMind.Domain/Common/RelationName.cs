namespace QueryMind.Domain.Common;

/// <summary>A schema-qualified table name. Value semantics, case-sensitive like PostgreSQL catalog names.</summary>
public sealed record RelationName
{
    public const string DefaultSchema = "public";

    public RelationName(string schema, string name)
    {
        if (string.IsNullOrWhiteSpace(schema))
        {
            throw new DomainException("Relation schema must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("Relation name must not be empty.");
        }

        Schema = schema;
        Name = name;
    }

    public string Schema { get; }

    public string Name { get; }

    /// <summary>SQL-ready qualified name, e.g. <c>public.orders</c> or <c>sales."Order Items"</c>.</summary>
    public string QualifiedName => SqlIdentifier.Quote(Schema) + "." + SqlIdentifier.Quote(Name);

    /// <summary>Creates a relation name, defaulting the schema to <c>public</c> when it is missing.</summary>
    public static RelationName Create(string? schema, string name)
        => new(string.IsNullOrWhiteSpace(schema) ? DefaultSchema : schema, name);

    /// <summary>Parses <c>table</c>, <c>schema.table</c> or <c>db.schema.table</c> SQL text.</summary>
    public static RelationName Parse(string text)
    {
        IReadOnlyList<string> parts = SqlIdentifier.SplitQualifiedName(text);
        return parts.Count switch
        {
            1 => new RelationName(DefaultSchema, parts[0]),
            2 => new RelationName(parts[0], parts[1]),
            3 => new RelationName(parts[1], parts[2]),
            _ => throw new DomainException($"Invalid relation name '{text}'."),
        };
    }

    public override string ToString() => QualifiedName;
}
