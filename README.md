# QueryMind

**Workload-aware PostgreSQL index & query optimization engine.**

QueryMind is not an LLM wrapper. Its core is a deterministic engine that parses PostgreSQL
`EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)` output, re-implements the relevant parts of the PostgreSQL
cost model to run *what-if* index simulations, and selects the index set that maximises
**read gain − write amplification penalty** for a whole workload under a storage budget.

> Status: **Phase 1 complete** — Domain + Application core, 272 passing tests, zero warnings.
> Phase 2 adds PostgreSQL 16 + HypoPG, the shadow benchmark runner and the AI explanation layer;
> Phase 3 the React dashboard; Phase 4 benchmarks, TPC-H-like seeder and CI.

## Solution layout

```
QueryMind.sln
├── src
│   ├── QueryMind.Domain            # Pure model, no dependencies
│   │   ├── Common                  # RelationName, SqlIdentifier, DomainException
│   │   ├── Plans                   # PlanNode, QueryPlan, PlanGraph, buffers, operator kinds
│   │   ├── Statistics              # pg_class / pg_stats / pg_index view of tables
│   │   ├── Workloads               # Workload, WorkloadQuery, StatementKind
│   │   ├── Analysis                # ScanAccess, ColumnPredicate, OrderRequirement, JoinOpportunity
│   │   ├── Indexing                # IndexCandidate (normalised), B-tree IndexSizeEstimator
│   │   └── Costing                 # Planner GUCs, write-cost parameters
│   ├── QueryMind.Application       # Deterministic engine
│   │   ├── Parsing                 # SQL tokenizer, expression parser, predicate extractor, statement inspector
│   │   ├── Plans                   # ExplainJsonParser, PlanBottleneckDetector
│   │   ├── Analysis                # ScanAccessExtractor (plan → per-scan access profiles)
│   │   ├── Indexing                # IndexCandidateGenerator
│   │   ├── Costing                 # IWhatIfCostEstimator, AnalyticalCostEstimator, WritePenaltyModel
│   │   ├── Selection               # WorkloadCostModel, Greedy, Knapsack DP, LocalSearchRefiner, engine
│   │   ├── Workloads               # WorkloadBuilder (SQL + EXPLAIN → Workload)
│   │   └── Advisor                 # IndexAdvisor (end-to-end pipeline, explainable report)
│   ├── QueryMind.Infrastructure    # Phase 2: Npgsql/HypoPG, shadow benchmark, SQLite history
│   └── QueryMind.Api               # Minimal API: /health, /api/v1/plans/analyze, /api/v1/advisor/recommend
└── tests
    ├── QueryMind.Domain.Tests
    ├── QueryMind.Application.Tests # realistic PG16 EXPLAIN fixtures under Fixtures/
    └── QueryMind.Api.Tests         # WebApplicationFactory integration tests
```

## Pipeline

1. **Parse** — `ExplainJsonParser` reads EXPLAIN JSON (PG 12–17; analysed or not; psql-decorated
   text is accepted) into an immutable plan tree with exclusive time/cost/buffers, q-error, parallel
   worker awareness and JSON-path error reporting.
2. **Diagnose** — `PlanBottleneckDetector` flags selective sequential scans, nested-loop rescans,
   row misestimates, sort/hash spills, lossy bitmaps, low cache hit ratio and non-sargable predicates.
3. **Extract accesses** — every base-table scan becomes a `ScanAccess`: sargable predicates parsed
   from `Filter` / `Index Cond` / `Recheck Cond`, a `Sort` (+`Limit`) directly above it, equi-joins that
   could become parameterised nested-loop lookups, and the columns it must return (VERBOSE).
4. **Generate candidates** — single-column, *equality-first-then-one-range* composites, order-providing
   indexes, join-key indexes and covering `INCLUDE` variants; deduplicated (B-tree backward-scan
   equivalence) and pruned against existing index prefixes and tiny tables.
5. **What-if costing** — `AnalyticalCostEstimator` mirrors `costsize.c` / `btcostestimate`: leaf page
   reads, descent charge, Mackert–Lohman heap fetches interpolated by `correlation²`, index-only
   visibility savings, Sort elimination with Limit short-circuit, parameterised lookups.
   Phase 2 plugs a HypoPG-backed estimator into the same `IWhatIfCostEstimator` contract.
6. **Write penalty** — `WritePenaltyModel` charges per-tuple B-tree maintenance (descent CPU, leaf
   write-back depending on key monotonicity, amortised page splits, WAL bytes) and VACUUM cleanup
   amortised over an autovacuum cycle. UPDATEs are **HOT-aware**: an index on a modified column makes
   every UPDATE non-HOT, so *all* indexes of the table pay — a super-additive effect.
7. **Select** — maximise

   ```
   Net(S) = Σ_q f_q · Σ_{a∈scans(q)} max_{i∈S} benefit(a,i)  −  Σ_w f_w · [M_w(E ∪ S) − M_w(E)]
   subject to Σ_{i∈S} size(i) ≤ budget
   ```

   with a benefit-density **greedy** (with best-single-item fallback, a ½-approximation for the
   additive case), an exact **0/1 knapsack DP** on the additive relaxation, and a **local search**
   (drop / add / swap) on the true, interaction-aware objective. The engine keeps the best result and
   reports every strategy's trace for explainability.

## Example outcome (from the test suite)

On a workload with a hot `orders` lookup, a top-N `ORDER BY created_at DESC LIMIT 20`, a frequent
`UPDATE orders SET status = …` and a 100k/h `INSERT INTO audit_log`:

* `orders(customer_id)` and `orders(created_at)` are recommended (>90 % workload cost reduction);
* `orders(status, created_at DESC)` is rejected even though it serves the top-N query, because indexing
  `status` would break HOT updates for every `UPDATE`;
* `audit_log(actor_id)` is rejected while inserts dominate, and recommended once lookups dominate.

## Build & test

```bash
dotnet build -c Release   # TreatWarningsAsErrors + latest-recommended analyzers
dotnet test  -c Release
```

Requires the .NET 8 SDK.
