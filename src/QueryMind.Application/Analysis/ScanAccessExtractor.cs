using QueryMind.Application.Parsing;
using QueryMind.Domain.Analysis;
using QueryMind.Domain.Common;
using QueryMind.Domain.Plans;

namespace QueryMind.Application.Analysis;

/// <summary>
/// Walks a query plan and produces one <see cref="ScanAccess"/> per base-relation scan, enriched with the
/// predicates evaluated at that scan, a Sort directly above it and equi-joins that could be turned into
/// parameterised index lookups.
/// </summary>
public sealed class ScanAccessExtractor
{
    public IReadOnlyList<ScanAccess> Extract(string queryId, QueryPlan plan)
    {
        ArgumentException.ThrowIfNullOrEmpty(queryId);
        ArgumentNullException.ThrowIfNull(plan);

        var aliases = new Dictionary<string, RelationName>(StringComparer.Ordinal);
        foreach (PlanNode node in plan.Nodes)
        {
            if (node.Relation is not null && node.EffectiveAlias is string alias)
            {
                aliases.TryAdd(alias, node.Relation);
            }
        }

        var builders = new Dictionary<int, AccessBuilder>();
        foreach (PlanNode node in plan.Nodes)
        {
            if (node.Kind.IsRelationScan() && node.Relation is not null)
            {
                builders[node.Id] = CreateBuilder(node);
            }
        }

        foreach (PlanNode node in plan.Nodes)
        {
            if (node.Kind is PlanOperatorKind.Sort or PlanOperatorKind.IncrementalSort)
            {
                AttachOrder(plan, node, builders);
            }
            else if (node.Kind.IsJoin())
            {
                AttachJoins(node, builders, aliases);
            }
        }

        return builders.Values
            .OrderBy(b => b.Node.Id)
            .Select(b => b.Build(queryId))
            .ToList();
    }

    private static AccessBuilder CreateBuilder(PlanNode node)
    {
        RelationName relation = node.Relation!;
        string alias = node.EffectiveAlias!;
        var conditions = new List<string?> { node.IndexCondition, node.Filter };
        if (node.Kind == PlanOperatorKind.BitmapHeapScan)
        {
            if (node.RecheckCondition is not null)
            {
                conditions.Add(node.RecheckCondition);
            }
            else
            {
                conditions.AddRange(node.DescendantsAndSelf()
                    .Where(d => d.Kind == PlanOperatorKind.BitmapIndexScan)
                    .Select(d => d.IndexCondition));
            }
        }

        var predicates = new List<ColumnPredicate>();
        var seen = new HashSet<(string, PredicateKind, string, string?)>();
        foreach (string? condition in conditions)
        {
            foreach (ExtractedPredicate extracted in PredicateExtractor.Extract(condition))
            {
                if (!BelongsTo(extracted.Column, alias, relation))
                {
                    continue;
                }

                bool isJoinParameter = extracted.OtherColumn is not null && !BelongsTo(extracted.OtherColumn, alias, relation);
                PredicateKind kind = extracted.OtherColumn is not null && !isJoinParameter ? PredicateKind.Other : extracted.Kind;
                string? comparedTo = extracted.ComparedTo ?? Describe(extracted.OtherColumn);
                if (seen.Add((extracted.Column.Name, kind, extracted.Operator, comparedTo)))
                {
                    predicates.Add(new ColumnPredicate(extracted.Column.Name, kind, extracted.Operator, extracted.ListSize, comparedTo, isJoinParameter));
                }
            }
        }

        HashSet<string>? required = null;
        if (node.Output.Count > 0)
        {
            required = new HashSet<string>(StringComparer.Ordinal);
            foreach (string output in node.Output)
            {
                SqlExpression? expression = ExpressionParser.TryParse(output);
                if (expression is null)
                {
                    // Unparseable output (e.g. whole-row reference): covering cannot be guaranteed.
                    required = null;
                    break;
                }

                foreach (ColumnExpression column in expression.Columns())
                {
                    if (BelongsTo(column, alias, relation))
                    {
                        required.Add(column.Name);
                    }
                }
            }

            if (required is not null)
            {
                foreach (ColumnPredicate predicate in predicates)
                {
                    required.Add(predicate.Column);
                }
            }
        }

        return new AccessBuilder(node, relation, alias, predicates, required);
    }

    private static void AttachOrder(QueryPlan plan, PlanNode sortNode, Dictionary<int, AccessBuilder> builders)
    {
        if (sortNode.Children.Count != 1 || !builders.TryGetValue(sortNode.Children[0].Id, out AccessBuilder? access))
        {
            return;
        }

        var keys = new List<OrderKey>();
        foreach (string text in sortNode.SortKeys)
        {
            ParsedSortKey? key = SortKeyParser.TryParse(text);
            if (key?.Column is not ColumnExpression column || !BelongsTo(column, access.Alias, access.Relation))
            {
                return;
            }

            keys.Add(new OrderKey(column.Name, key.Direction));
        }

        if (keys.Count == 0)
        {
            return;
        }

        PlanNode? parent = plan.GetParent(sortNode);
        double? limit = parent?.Kind == PlanOperatorKind.Limit ? parent.Estimate.Rows : null;
        access.Order = new OrderRequirement(keys, sortNode.ExclusiveEstimatedCost, limit, sortNode.Id);
    }

    private static void AttachJoins(PlanNode join, Dictionary<int, AccessBuilder> builders, Dictionary<string, RelationName> aliases)
    {
        if (join.Children.Count != 2)
        {
            return;
        }

        string? condition = join.Kind switch
        {
            PlanOperatorKind.HashJoin => join.HashCondition,
            PlanOperatorKind.MergeJoin => join.MergeCondition,
            _ => join.JoinFilter,
        };

        foreach (ExtractedPredicate predicate in PredicateExtractor.Extract(condition))
        {
            if (predicate.Kind != PredicateKind.Equality || predicate.OtherColumn is null || predicate.Column.Qualifier is null)
            {
                continue;
            }

            // A nested loop can only parameterise its inner (second) child.
            int firstSide = join.Kind == PlanOperatorKind.NestedLoop ? 1 : 0;
            for (int side = firstSide; side < 2; side++)
            {
                if (!TryFindAccess(join.Children[side], predicate.Column.Qualifier, builders, out AccessBuilder? access, out double extraCost))
                {
                    continue;
                }

                PlanNode other = join.Children[1 - side];
                double outerRows = other.Actual is { WasExecuted: true } actual ? actual.TotalRows : other.Estimate.Rows;
                RelationName? otherRelation = predicate.OtherColumn.Qualifier is string q ? aliases.GetValueOrDefault(q) : null;
                double replaced = access!.BaselineCostPerLoop * access.Loops + extraCost;
                access.Joins.Add(new JoinOpportunity(predicate.Column.Name, otherRelation, Math.Max(1, outerRows), replaced, join.Id));
            }
        }
    }

    private static bool TryFindAccess(PlanNode start, string alias, Dictionary<int, AccessBuilder> builders, out AccessBuilder? access, out double extraCost)
    {
        extraCost = 0;
        PlanNode current = start;
        while (true)
        {
            if (builders.TryGetValue(current.Id, out AccessBuilder? found))
            {
                access = string.Equals(found.Alias, alias, StringComparison.Ordinal) ? found : null;
                return access is not null;
            }

            if (current.Kind is not (PlanOperatorKind.Hash or PlanOperatorKind.Sort or PlanOperatorKind.Materialize) || current.Children.Count != 1)
            {
                access = null;
                return false;
            }

            if (current.Kind is PlanOperatorKind.Sort or PlanOperatorKind.Materialize)
            {
                extraCost += current.ExclusiveEstimatedCost * current.EffectiveLoops;
            }

            current = current.Children[0];
        }
    }

    private static bool BelongsTo(ColumnExpression column, string alias, RelationName relation)
        => column.Qualifier is null
            || string.Equals(column.Qualifier, alias, StringComparison.Ordinal)
            || string.Equals(column.Qualifier, relation.Name, StringComparison.Ordinal);

    private static string? Describe(ColumnExpression? column)
        => column is null ? null : column.Qualifier is null ? column.Name : column.Qualifier + "." + column.Name;

    private sealed class AccessBuilder
    {
        public AccessBuilder(PlanNode node, RelationName relation, string alias, List<ColumnPredicate> predicates, HashSet<string>? requiredColumns)
        {
            Node = node;
            Relation = relation;
            Alias = alias;
            Predicates = predicates;
            RequiredColumns = requiredColumns;

            if (node.ExecutesInParallelWorker && node.Actual is { WasExecuted: true } parallel)
            {
                // Per-worker averages: collapse to one logical scan with the summed row count.
                Loops = 1;
                RowsPerLoop = parallel.TotalRows;
            }
            else
            {
                Loops = node.EffectiveLoops;
                RowsPerLoop = node.Actual is { WasExecuted: true } actual ? actual.Rows : node.Estimate.Rows;
            }

            BaselineCostPerLoop = node.Estimate.TotalCost;
        }

        public PlanNode Node { get; }

        public RelationName Relation { get; }

        public string Alias { get; }

        public List<ColumnPredicate> Predicates { get; }

        public HashSet<string>? RequiredColumns { get; }

        public double Loops { get; }

        public double RowsPerLoop { get; }

        public double BaselineCostPerLoop { get; }

        public OrderRequirement? Order { get; set; }

        public List<JoinOpportunity> Joins { get; } = new();

        public ScanAccess Build(string queryId) => new(
            queryId,
            Node.Id,
            Relation,
            Alias,
            Node.Kind,
            Predicates,
            BaselineCostPerLoop,
            Loops,
            RowsPerLoop,
            Order,
            Joins,
            RequiredColumns);
    }
}
