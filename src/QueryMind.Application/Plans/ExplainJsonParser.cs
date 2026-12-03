using System.Globalization;
using System.Text;
using System.Text.Json;
using QueryMind.Domain.Common;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Plans;

/// <summary>
/// Parses the output of <c>EXPLAIN (ANALYZE, BUFFERS, VERBOSE, FORMAT JSON)</c> (PostgreSQL 12–17) into an
/// immutable <see cref="QueryPlan"/>. Works equally for plain <c>EXPLAIN (FORMAT JSON)</c>, in which case
/// actual execution fields are absent. Text copied from psql (header, <c>+</c> continuation markers,
/// <c>(1 row)</c> footer) is accepted as well.
/// </summary>
public sealed class ExplainJsonParser
{
    private static readonly System.Buffers.SearchValues<char> JsonStartCharacters = System.Buffers.SearchValues.Create("[{");

    private static readonly HashSet<string> KnownNodeProperties = new(StringComparer.Ordinal)
    {
        "Node Type", "Parent Relationship", "Subplan Name", "Parallel Aware", "Async Capable", "Relation Name",
        "Schema", "Alias", "Index Name", "Scan Direction", "Join Type", "Inner Unique", "Strategy", "Operation",
        "CTE Name", "Startup Cost", "Total Cost", "Plan Rows", "Plan Width", "Actual Startup Time",
        "Actual Total Time", "Actual Rows", "Actual Loops", "Filter", "Index Cond", "Recheck Cond", "Hash Cond",
        "Merge Cond", "Join Filter", "Rows Removed by Filter", "Rows Removed by Join Filter",
        "Rows Removed by Index Recheck", "Heap Fetches", "Exact Heap Blocks", "Lossy Heap Blocks", "Sort Key",
        "Group Key", "Output", "Sort Method", "Sort Space Used", "Sort Space Type", "Hash Buckets", "Hash Batches",
        "Original Hash Batches", "Peak Memory Usage", "Workers Planned", "Workers Launched", "Plans",
        "Shared Hit Blocks", "Shared Read Blocks", "Shared Dirtied Blocks", "Shared Written Blocks",
        "Local Hit Blocks", "Local Read Blocks", "Local Dirtied Blocks", "Local Written Blocks", "Temp Read Blocks",
        "Temp Written Blocks", "I/O Read Time", "I/O Write Time", "Shared I/O Read Time", "Shared I/O Write Time",
    };

    /// <summary>Parses a single-statement EXPLAIN result.</summary>
    public QueryPlan Parse(string explainOutput)
    {
        IReadOnlyList<QueryPlan> plans = ParseAll(explainOutput);
        return plans.Count == 1
            ? plans[0]
            : throw new ExplainParseException($"Expected exactly one plan but found {plans.Count}.", "$");
    }

    /// <summary>Parses every plan contained in the EXPLAIN output.</summary>
    public IReadOnlyList<QueryPlan> ParseAll(string explainOutput)
    {
        ArgumentNullException.ThrowIfNull(explainOutput);
        string json = Normalize(explainOutput);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new ExplainParseException("EXPLAIN output is not valid JSON: " + ex.Message, "$", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            var plans = new List<QueryPlan>();
            switch (root.ValueKind)
            {
                case JsonValueKind.Array:
                    int index = 0;
                    foreach (JsonElement statement in root.EnumerateArray())
                    {
                        plans.Add(ParseStatement(statement, $"$[{index}]"));
                        index++;
                    }

                    break;
                case JsonValueKind.Object:
                    plans.Add(ParseStatement(root, "$"));
                    break;
                default:
                    throw new ExplainParseException("EXPLAIN JSON must be an array or an object.", "$");
            }

            if (plans.Count == 0)
            {
                throw new ExplainParseException("EXPLAIN JSON contains no plan.", "$");
            }

            return plans;
        }
    }

    /// <summary>Strips psql decoration around the JSON document.</summary>
    internal static string Normalize(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length > 0 && (trimmed[0] == '[' || trimmed[0] == '{'))
        {
            return trimmed;
        }

        int start = trimmed.AsSpan().IndexOfAny(JsonStartCharacters);
        if (start < 0)
        {
            throw new ExplainParseException("No JSON document found in EXPLAIN output.", "$");
        }

        var builder = new StringBuilder();
        foreach (string rawLine in trimmed[start..].Split('\n'))
        {
            string line = rawLine.TrimEnd('\r', ' ');
            if (line.StartsWith('(') && line.EndsWith("row)", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.EndsWith('+'))
            {
                line = line[..^1];
            }

            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    private static QueryPlan ParseStatement(JsonElement statement, string path)
    {
        if (statement.ValueKind != JsonValueKind.Object)
        {
            throw new ExplainParseException("Each EXPLAIN entry must be an object.", path);
        }

        if (!statement.TryGetProperty("Plan", out JsonElement planElement))
        {
            throw new ExplainParseException("Missing 'Plan' property.", path);
        }

        int nextId = 0;
        PlanNode root = ParseNode(planElement, path + ".Plan", ref nextId, insideParallelWorker: false);

        BufferUsage? planningBuffers = null;
        if (statement.TryGetProperty("Planning", out JsonElement planning) && planning.ValueKind == JsonValueKind.Object)
        {
            planningBuffers = ParseBuffers(planning, path + ".Planning");
        }

        var triggers = new List<TriggerExecution>();
        if (statement.TryGetProperty("Triggers", out JsonElement triggerArray) && triggerArray.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (JsonElement trigger in triggerArray.EnumerateArray())
            {
                string triggerPath = $"{path}.Triggers[{i++}]";
                triggers.Add(new TriggerExecution(
                    GetString(trigger, "Trigger Name", triggerPath) ?? "trigger",
                    GetString(trigger, "Relation", triggerPath),
                    GetDouble(trigger, "Time", triggerPath) ?? 0,
                    GetDouble(trigger, "Calls", triggerPath) ?? 0));
            }
        }

        return new QueryPlan(
            root,
            GetDouble(statement, "Planning Time", path),
            GetDouble(statement, "Execution Time", path),
            planningBuffers,
            triggers);
    }

    private static PlanNode ParseNode(JsonElement element, string path, ref int nextId, bool insideParallelWorker)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ExplainParseException("Plan node must be an object.", path);
        }

        int id = nextId++;
        string nodeType = GetString(element, "Node Type", path)
            ?? throw new ExplainParseException("Plan node is missing 'Node Type'.", path);
        PlanOperatorKind kind = PlanOperatorKinds.FromNodeType(nodeType);

        var children = new List<PlanNode>();
        if (element.TryGetProperty("Plans", out JsonElement plans))
        {
            if (plans.ValueKind != JsonValueKind.Array)
            {
                throw new ExplainParseException("'Plans' must be an array.", path);
            }

            bool childrenParallel = insideParallelWorker || (kind.IsParallelGather() && (GetInt(element, "Workers Launched", path) ?? GetInt(element, "Workers Planned", path) ?? 0) > 0);
            int index = 0;
            foreach (JsonElement child in plans.EnumerateArray())
            {
                children.Add(ParseNode(child, $"{path}.Plans[{index++}]", ref nextId, childrenParallel));
            }
        }

        string? relationName = GetString(element, "Relation Name", path);
        ActualExecution? actual = null;
        double? loops = GetDouble(element, "Actual Loops", path);
        if (loops is not null)
        {
            actual = new ActualExecution(
                GetDouble(element, "Actual Startup Time", path) ?? 0,
                GetDouble(element, "Actual Total Time", path) ?? 0,
                GetDouble(element, "Actual Rows", path) ?? 0,
                loops.Value);
        }

        SortDetails? sort = null;
        if (element.TryGetProperty("Sort Method", out _) || element.TryGetProperty("Sort Space Type", out _))
        {
            sort = new SortDetails(GetString(element, "Sort Method", path), GetLong(element, "Sort Space Used", path), GetString(element, "Sort Space Type", path));
        }

        HashDetails? hash = null;
        if (element.TryGetProperty("Hash Buckets", out _))
        {
            hash = new HashDetails(
                GetLong(element, "Hash Buckets", path),
                GetLong(element, "Hash Batches", path),
                GetLong(element, "Original Hash Batches", path),
                GetLong(element, "Peak Memory Usage", path));
        }

        return new PlanNode
        {
            Id = id,
            NodeType = nodeType,
            ParentRelationship = GetString(element, "Parent Relationship", path),
            SubplanName = GetString(element, "Subplan Name", path),
            Relation = relationName is null ? null : RelationName.Create(GetString(element, "Schema", path), relationName),
            Alias = GetString(element, "Alias", path),
            IndexName = GetString(element, "Index Name", path),
            ScanDirection = GetString(element, "Scan Direction", path),
            JoinType = GetString(element, "Join Type", path),
            InnerUnique = GetBool(element, "Inner Unique", path),
            Strategy = GetString(element, "Strategy", path),
            Operation = GetString(element, "Operation", path),
            CteName = GetString(element, "CTE Name", path),
            ParallelAware = GetBool(element, "Parallel Aware", path) ?? false,
            ExecutesInParallelWorker = insideParallelWorker,
            Estimate = new PlanEstimate(
                RequireDouble(element, "Startup Cost", path),
                RequireDouble(element, "Total Cost", path),
                RequireDouble(element, "Plan Rows", path),
                GetInt(element, "Plan Width", path) ?? 0),
            Actual = actual,
            Buffers = ParseBuffers(element, path),
            Filter = GetString(element, "Filter", path),
            IndexCondition = GetString(element, "Index Cond", path),
            RecheckCondition = GetString(element, "Recheck Cond", path),
            HashCondition = GetString(element, "Hash Cond", path),
            MergeCondition = GetString(element, "Merge Cond", path),
            JoinFilter = GetString(element, "Join Filter", path),
            RowsRemovedByFilter = GetDouble(element, "Rows Removed by Filter", path) ?? 0,
            RowsRemovedByJoinFilter = GetDouble(element, "Rows Removed by Join Filter", path) ?? 0,
            RowsRemovedByIndexRecheck = GetDouble(element, "Rows Removed by Index Recheck", path) ?? 0,
            HeapFetches = GetDouble(element, "Heap Fetches", path),
            ExactHeapBlocks = GetLong(element, "Exact Heap Blocks", path),
            LossyHeapBlocks = GetLong(element, "Lossy Heap Blocks", path),
            SortKeys = GetStringArray(element, "Sort Key", path),
            GroupKeys = GetStringArray(element, "Group Key", path),
            Output = GetStringArray(element, "Output", path),
            Sort = sort,
            Hash = hash,
            WorkersPlanned = GetInt(element, "Workers Planned", path),
            WorkersLaunched = GetInt(element, "Workers Launched", path),
            AdditionalProperties = CollectAdditionalProperties(element),
            Children = children,
        };
    }

    private static BufferUsage ParseBuffers(JsonElement element, string path) => new()
    {
        SharedHit = GetLong(element, "Shared Hit Blocks", path) ?? 0,
        SharedRead = GetLong(element, "Shared Read Blocks", path) ?? 0,
        SharedDirtied = GetLong(element, "Shared Dirtied Blocks", path) ?? 0,
        SharedWritten = GetLong(element, "Shared Written Blocks", path) ?? 0,
        LocalHit = GetLong(element, "Local Hit Blocks", path) ?? 0,
        LocalRead = GetLong(element, "Local Read Blocks", path) ?? 0,
        LocalDirtied = GetLong(element, "Local Dirtied Blocks", path) ?? 0,
        LocalWritten = GetLong(element, "Local Written Blocks", path) ?? 0,
        TempRead = GetLong(element, "Temp Read Blocks", path) ?? 0,
        TempWritten = GetLong(element, "Temp Written Blocks", path) ?? 0,
        IoReadTimeMs = GetDouble(element, "I/O Read Time", path) ?? GetDouble(element, "Shared I/O Read Time", path) ?? 0,
        IoWriteTimeMs = GetDouble(element, "I/O Write Time", path) ?? GetDouble(element, "Shared I/O Write Time", path) ?? 0,
    };

    private static Dictionary<string, string> CollectAdditionalProperties(JsonElement element)
    {
        var extra = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!KnownNodeProperties.Contains(property.Name))
            {
                extra[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? string.Empty
                    : property.Value.GetRawText();
            }
        }

        return extra;
    }

    private static string? GetString(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => throw new ExplainParseException($"Property '{name}' must be a string.", path),
        };
    }

    private static double? GetDouble(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            return parsed;
        }

        throw new ExplainParseException($"Property '{name}' must be numeric.", path);
    }

    private static double RequireDouble(JsonElement element, string name, string path)
        => GetDouble(element, name, path) ?? throw new ExplainParseException($"Plan node is missing '{name}'.", path);

    private static long? GetLong(JsonElement element, string name, string path)
        => GetDouble(element, name, path) is double value ? (long)Math.Round(value) : null;

    private static int? GetInt(JsonElement element, string name, string path)
        => GetDouble(element, name, path) is double value ? (int)Math.Round(value) : null;

    private static bool? GetBool(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ExplainParseException($"Property '{name}' must be a boolean.", path),
        };
    }

    private static IReadOnlyList<string> GetStringArray(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return Array.Empty<string>();
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new ExplainParseException($"Property '{name}' must be an array.", path);
        }

        var items = new List<string>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            items.Add(item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.GetRawText());
        }

        return items;
    }
}
