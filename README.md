# QueryMind

**Workload-aware PostgreSQL index & query optimization engine.**

QueryMind is not an LLM wrapper. Its core is a deterministic engine that parses PostgreSQL
`EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)` output, re-implements the relevant parts of the PostgreSQL
cost model to run *what-if* index simulations, and selects the index set that maximises
**read gain − write amplification penalty** for a whole workload under a storage budget.

> Status: **Phase 3 complete**: PostgreSQL 16 + HypoPG what-if simulation, shadow benchmark validation,
> hybrid AI explanations, a secured REST + SignalR API and a React dashboard. 358 .NET tests (including end-to-end
> tests against a real PostgreSQL 16 + HypoPG server) and 36 frontend tests, zero warnings.
> Phase 4 adds benchmark charts, a TPC-H-like seeder and CI.

![QueryMind dashboard](docs/images/dashboard.png)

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
│   │   ├── Explanations            # RuleBasedPlanAnalyzer, SqlRewriteAdvisor, IPlanExplanationProvider
│   │   ├── Simulation / Benchmarking # IWhatIfSimulator, IShadowBenchmarkRunner contracts + reports
│   │   └── Live                    # LiveWorkloadAdvisor (capture plans + stats → advise → verify)
│   ├── QueryMind.Infrastructure
│   │   ├── Postgres                # Npgsql data sources (target/shadow), EXPLAIN capture, pg_stats reader
│   │   ├── HypoPg                  # HypoPgWhatIfSimulator
│   │   ├── Benchmarking            # ShadowBenchmarkRunner
│   │   ├── Ai                      # Anthropic SDK + OpenAI clients, hybrid provider, grounded prompt
│   │   └── Persistence             # SqliteReportStore (report history)
│   └── QueryMind.Api               # Controllers, SignalR hub, background jobs, API key/JWT, rate limiting
├── docker/postgres                 # postgres:16 + postgresql-16-hypopg image, target_db + shadow_db init
├── scripts/clone-target-to-shadow.sh
└── tests
    ├── QueryMind.Domain.Tests
    ├── QueryMind.Application.Tests # realistic PG16 EXPLAIN fixtures under Fixtures/
    ├── QueryMind.Infrastructure.Tests # LLM clients (stubbed HTTP), hybrid fallback, SQLite store, options
    ├── QueryMind.Api.Tests         # WebApplicationFactory: auth, rate limits, jobs, problem details
    └── QueryMind.IntegrationTests  # real PostgreSQL 16 + HypoPG: simulator, shadow benchmark, API + SignalR E2E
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

## Phase 2: validating recommendations against PostgreSQL

```
             ┌──────────── target_db (read-only + HypoPG) ────────────┐
 SQL ──► EXPLAIN (VERBOSE, FORMAT JSON) ──► pg_class/pg_stats/pg_index ──► IndexAdvisor
                                                                            │ best set
             HypoPG: hypopg_create_index → EXPLAIN → hypopg_reset  ◄────────┤ (what-if)
                                                                            │
             ┌──────────── shadow_db (isolated copy) ─────────────────┐     │
             EXPLAIN (ANALYZE, BUFFERS) ×N → CREATE INDEX → ×N → DROP INDEX ◄┘ (shadow benchmark)
```

* **What-if simulator** (`HypoPgWhatIfSimulator`): one dedicated connection (hypothetical indexes are backend
  local), `hypopg_reset()` before and in `finally`; baseline plans, plans with all candidates, plus an isolated
  pass per candidate. Reports planner cost per query, which hypothetical index the planner picked, HypoPG's size
  estimate and the number of hypothetical indexes left (always 0). Parameterised statements (`$1`) are planned
  generically via `PREPARE` + `plan_cache_mode = force_generic_plan`.
* **Shadow benchmark** (`ShadowBenchmarkRunner`): validates every statement first, measures warm-up + N runs of
  `EXPLAIN (ANALYZE, BUFFERS)` (median time, shared hit/read blocks), builds the indexes for real
  (`pg_relation_size`, build time), measures again and drops every index it created — also on failure or
  cancellation. Writes run inside rolled-back transactions; pre-existing indexes are measured but never dropped.
* **Hybrid explanations**: `RuleBasedPlanAnalyzer` turns findings and cost shares (Seq Scan, row misestimates,
  expensive Sort / Hash Join, spills…) into root causes and proposes rewrites (NOT IN → NOT EXISTS, sargable date
  ranges, keyset pagination, explicit columns, expression / trigram indexes). With an Anthropic key the official
  Anthropic .NET SDK (`claude-opus-5-5`, structured JSON output) is used, with an OpenAI key Chat Completions with a
  strict JSON schema; any failure, timeout or refusal falls back to the deterministic result.

### Measured on a 1M-row `orders` table (local PostgreSQL 16.15 + HypoPG 1.4.0)

`POST /api/v1/benchmarks` with no explicit indexes lets the advisor pick the set and benchmarks it on `shadow_db`
(5 measured runs + 1 warm-up):

| Query | Before (median) | After (median) | Shared blocks | Index used |
|---|---:|---:|---:|---|
| `WHERE customer_id = 4242` | 15.18 ms | 0.018 ms | 7 875 → 4 | `orders(customer_id) INCLUDE (id, total)` |
| `WHERE status = 'paid' ORDER BY created_at DESC LIMIT 20` | 26.49 ms | 0.014 ms | 7 989 → 4 | `orders(status, created_at DESC) INCLUDE (id, total)` |
| `INSERT …` | 0.027 ms | 0.019 ms | 3 → 9 | – |

Frequency-weighted workload time dropped by **99.9 %**; the two indexes took 92.5 MB and 1.1 s to build and were
dropped afterwards. The HypoPG verification of the same workload predicted a 99.9 % planner-cost reduction.

## API

All endpoints except `/health` and `POST /api/v1/auth/token` require `X-Api-Key` or `Authorization: Bearer <jwt>`.

| Method | Path | Purpose |
|---|---|---|
| POST | `/api/v1/auth/token` | Exchange an API key for a JWT |
| POST | `/api/v1/auth/demo` | Anonymous demo JWT (only when `QueryMind:Security:DemoMode` is on; 404 otherwise) |
| POST | `/api/v1/plans/analyze` | EXPLAIN JSON → plan graph + findings |
| POST | `/api/v1/plans/capture` | Capture a plan from `target_db` (ANALYZE only for SELECT) |
| POST | `/api/v1/plans/explain` | Root causes + rewrites (LLM or rule-based) |
| POST | `/api/v1/advisor/recommend` | Offline advisor (caller-supplied plans + statistics) |
| POST | `/api/v1/advisor/live` | Live advisor on `target_db`, verified with HypoPG |
| POST | `/api/v1/simulations` | Background HypoPG what-if job (202 + job) |
| POST | `/api/v1/benchmarks` | Background shadow benchmark job (202 + job) |
| GET/DELETE | `/api/v1/jobs/{id}` | Job status / cancellation |
| GET | `/api/v1/reports[?kind=]`, `/api/v1/reports/{id}` | Persisted report history (SQLite) |
| GET | `/api/v1/database/status` | Target/shadow connectivity, server and HypoPG versions |

**SignalR** hub `/hubs/progress` (API key via `X-Api-Key`/`api_key`, or JWT via `access_token`): call
`Subscribe(jobId)` and receive `simulation.progress` / `benchmark.progress` (percent, stage, message),
`job.completed` and `job.failed`. Rate limiting is per client: a global fixed window, a stricter `heavy` policy for
simulations, benchmarks and live analysis, and a per-IP limit on token issuance (429 + `Retry-After`).

## Phase 3: web dashboard (`web/`)

React 18 + TypeScript (strict, `noUncheckedIndexedAccess`, `exactOptionalPropertyTypes`) + Vite + Tailwind,
`@xyflow/react` for plan trees, `@microsoft/signalr` for live progress and `lucide-react` icons. Dark-first UI.

| Area | What it does |
|---|---|
| **Top bar** | One-click demo session or API key → JWT exchange; live hub status; target DB / PG / HypoPG versions |
| **Workload Studio** | Queries with per-hour frequencies (SELECT/INSERT/UPDATE/DELETE mix bar), `Max Index Storage MB` and `Write Penalty Weight` sliders, three templates on the demo dataset |
| **Live pipeline** | One shadow benchmark job streamed over `benchmark.progress`: workload analysis (0–20%) → HypoPG what-if (20–40%) → shadow DB build + `EXPLAIN ANALYZE` before/after (40–100%) |
| **`QueryPlanCanvas`** | Hierarchical plan tree per query: operator, estimated vs actual rows with amber/red badges for 10×/100× misestimates, cost, exclusive ms, rows removed by filters; toggle *Optimizasyon Öncesi / Sonrası Plan* (measured plans from the shadow DB, or HypoPG estimates before a benchmark) |
| **Index candidates** | Read gain, write penalty, net cost-benefit, size MB and the advisor's decision: *Seçildi*, or *Elendi* with the reason (Bütçe, Yazma Cezası, Kazanç Yok, Gereksiz) |
| **Root-cause drawer** | AI or rule-based root causes and query rewrite suggestions for a query, or DDL, scores and HypoPG verification for an index |

The write penalty weight is a first-class advisor input (`writePenaltyWeight`, 0–10, default 1) on
`/advisor/recommend`, `/advisor/live`, `/simulations` and `/benchmarks`; every scored candidate now carries a
`decision`, and benchmark reports include the advisor and HypoPG reports that produced them.

```bash
./scripts/seed-demo.sh   # demo dataset on target_db, cloned to shadow_db: 50k customers, 1M orders,
                         # ~2.5M order_items, 5k products, 500k event_log rows (~40 s)

# API in Development: demo sessions on, CORS for the Vite dev server
cd src/QueryMind.Api && ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 dotnet run

# dashboard (proxies /api and /hubs to QUERYMIND_API_URL, default http://localhost:5080)
cd web && npm ci && npm run dev    # http://localhost:5173
npm run build && npm run lint && npm test
```

## Running locally

```bash
export QUERYMIND_API_KEY=change-me-at-least-16-chars
export QUERYMIND_JWT_SIGNING_KEY=change-me-to-a-random-value-of-32-bytes-or-more
export ANTHROPIC_API_KEY=...        # optional; or OPENAI_API_KEY; neither → rule-based explanations
docker compose up --build           # postgres:16 + hypopg (target_db, shadow_db) and the API on :8080
./scripts/clone-target-to-shadow.sh # refresh shadow_db from target_db after loading data
```

## Build & test

```bash
dotnet build -c Release   # TreatWarningsAsErrors + latest-recommended analyzers
dotnet test  -c Release

# integration tests against a real server with the hypopg extension available
export QUERYMIND_TEST_POSTGRES="Host=localhost;Username=postgres;Password=postgres;Database=postgres"
dotnet test -c Release tests/QueryMind.IntegrationTests
```

Requires the .NET 8 SDK. Integration tests create and drop their own databases and are skipped when
`QUERYMIND_TEST_POSTGRES` is not set.
