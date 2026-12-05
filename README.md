# QueryMind

[![CI](https://github.com/berkaytuncdemir/querymind/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/berkaytuncdemir/querymind/actions/workflows/ci.yml)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)
![PostgreSQL 16 + HypoPG](https://img.shields.io/badge/PostgreSQL-16%20%2B%20HypoPG-336791)
![React 18](https://img.shields.io/badge/React-18%20%2B%20TypeScript-149ECA)

**Workload-aware PostgreSQL index & query optimization engine.**

QueryMind is not an LLM wrapper. Its core is a deterministic engine that parses PostgreSQL
`EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)` output, re-implements the relevant parts of the PostgreSQL cost model,
and selects the index set that maximises **read gain − write amplification penalty** for a *whole workload* under
a storage budget. Every recommendation is then checked twice against a real server: by the planner, with
**HypoPG** hypothetical indexes, and by the stopwatch, by building the indexes on an isolated **shadow database**
and re-running `EXPLAIN ANALYZE`.

![QueryMind dashboard](docs/screenshots/dashboard.png)

## Highlights

| | |
|---|---|
| **1M-order benchmark** | Advisor picks **3 of 15** candidates within a 256 MB budget (117.5 MB). Prediction vs. reality: cost model **−92.6 %**, HypoPG planner **−99.95 %**, shadow-DB measurement **22.54 s → 39.15 ms** of frequency-weighted workload time per hour (**−99.83 %**). Baseline: primary keys only, no secondary indexes ([details](#benchmark-e-commerce-template-on-1m-orders)) |
| **Write-aware** | HOT-update-aware B-tree maintenance model; a tunable *write penalty weight* rejects indexes whose writes cost more than their reads save |
| **Validated** | HypoPG what-if plans + shadow DB `EXPLAIN ANALYZE` before/after, indexes always dropped afterwards |
| **Explainable** | Every candidate carries a decision (selected / rejected: budget, write penalty, no read gain, subsumed / redundant) and every query a root-cause analysis |
| **Fast demo data** | 7.1M rows (two databases) with Zipf/Pareto skew loaded by binary `COPY` in **6.4 s** (~1.1M rows/s) |
| **Quality gates** | 379 .NET tests (17 against a real PostgreSQL 16 + HypoPG) and 41 frontend tests, zero warnings, strict TypeScript + type-checked ESLint |

## Quick start (one command)

```bash
docker compose up --build
```

| Service | URL | Notes |
|---|---|---|
| Dashboard | http://localhost:3000 | nginx: static UI + reverse proxy for `/api` and the SignalR hub |
| API | http://localhost:8080 | `X-Api-Key: local-compose-api-key-change-me` (or a demo JWT) |
| PostgreSQL | `localhost:5432` | `target_db` + `shadow_db`, HypoPG and `pg_stat_statements` installed |

All three containers have health checks and start in dependency order. On first start the API loads the demo
dataset into both databases (`QUERYMIND_SEED_SCALE`, default 1), so the dashboard is usable immediately:
click **Demo session**, pick a template, then **Analyze + HypoPG** or **Shadow Benchmark**.

The defaults are for a local machine. For anything shared set `QUERYMIND_API_KEY`, `QUERYMIND_JWT_SIGNING_KEY`
(32+ bytes), `QUERYMIND_DEMO_MODE=false` and `POSTGRES_PASSWORD`. `ANTHROPIC_API_KEY` or `OPENAI_API_KEY` enables
LLM explanations; without them the deterministic rule-based analyzer is used.

## Architecture

```mermaid
flowchart LR
    subgraph Browser
        UI["React dashboard<br/>Workload Studio · Plan canvas · Charts"]
    end
    subgraph web["web (nginx)"]
        Static[Static assets]
        Proxy["Reverse proxy<br/>/api · /hubs"]
    end
    subgraph api["api (.NET 8)"]
        REST[REST controllers]
        Hub["SignalR hub<br/>/hubs/progress"]
        Jobs["Job queue + worker"]
        Engine["Deterministic engine<br/>parse · diagnose · cost · select"]
        Sim[HypoPG simulator]
        Bench[Shadow benchmark runner]
        Seeder[Binary COPY seeder]
        AI["Hybrid explanations<br/>rule-based · Claude · OpenAI"]
        History[(SQLite report history)]
    end
    subgraph postgres["postgres 16 + HypoPG"]
        Target[(target_db)]
        Shadow[(shadow_db)]
    end
    UI --> Static
    UI -- "fetch / WebSocket" --> Proxy --> REST & Hub
    REST --> Engine & Jobs & AI
    Jobs --> Sim & Bench & Seeder
    Jobs -- "progress events" --> Hub
    Jobs --> History
    Engine -- "EXPLAIN, pg_stats" --> Target
    Sim -- "hypopg_create_index + EXPLAIN" --> Target
    Bench -- "CREATE INDEX, EXPLAIN ANALYZE, DROP" --> Shadow
    Seeder -- "COPY FORMAT BINARY" --> Target & Shadow
```

Clean Architecture: `Domain` (pure model) ← `Application` (engine, no I/O) ← `Infrastructure` (Npgsql, HypoPG,
Anthropic SDK, SQLite) ← `Api` (ASP.NET Core, SignalR, auth, rate limiting). The engine is fully testable from
EXPLAIN JSON fixtures; everything that touches PostgreSQL sits behind interfaces.

## How a recommendation is made

```mermaid
flowchart TD
    W["Workload: SQL + frequency per hour"] --> C["Capture plans<br/>EXPLAIN (VERBOSE, FORMAT JSON)"]
    C --> S["Read statistics<br/>pg_class · pg_stats · pg_index"]
    S --> A["Extract scan accesses<br/>predicates · sort+limit · join keys · output columns"]
    A --> G["Generate candidates<br/>equality-first composites · order-providing · covering INCLUDE"]
    G --> M["Cost model<br/>read gain per access − write penalty per write"]
    M --> X["Select under budget<br/>greedy · knapsack DP · local search"]
    X --> D{"Decision per candidate"}
    D -->|selected| H["HypoPG what-if<br/>planner cost before / after"]
    D -->|rejected| R["Reason: budget · write penalty ·<br/>no read gain · subsumed / redundant"]
    H --> B["Shadow DB benchmark<br/>EXPLAIN ANALYZE ×N → CREATE INDEX → ×N → DROP"]
    B --> Rep["Report: measured speedup,<br/>buffers, index sizes, plans"]
```

## Algorithmic decisions

### 1. Write-penalty cost function

An index is only worth having if the reads it speeds up outweigh the maintenance every write pays for it. For an
index set `S` on top of the existing indexes `E`:

```
Net(S) = Σ_q f_q · Σ_{a ∈ scans(q)} max_{i ∈ S} benefit(a, i)          read gain
       − λ · Σ_w f_w · [ M_w(E ∪ S) − M_w(E) ]                         write penalty
subject to Σ_{i ∈ S} size(i) ≤ budget
```

* `benefit(a, i)` comes from an analytical estimator that mirrors `costsize.c` / `btcostestimate`: descent cost,
  leaf pages, Mackert–Lohman heap fetches interpolated by `correlation²`, index-only visibility savings, and Sort
  elimination with `LIMIT` short-circuit.
* `M_w` charges per-tuple B-tree maintenance: descent CPU, leaf write-back depending on key monotonicity, amortised
  page splits, WAL bytes, and VACUUM work. UPDATEs are **HOT-aware**: indexing a column that an UPDATE modifies makes
  every such UPDATE non-HOT, so *all* indexes of the table pay. The effect is super-additive.
* `λ` is the **write penalty weight** (0–10, default 1), a slider in the dashboard. With `λ = 0` the advisor
  ignores writes; on the write-heavy template `λ = 1.5` rejects three `event_log` indexes with a *Yazma Cezası*
  (write penalty) reason.
* Selection runs a benefit-density **greedy** (½-approximation with the best-single-item fallback), an exact
  **0/1 knapsack DP** on the additive relaxation and a **local search** (drop / add / swap) on the true,
  interaction-aware objective, and keeps the best result.
* **Index subsumption.** Index A subsumes B when both are on the same table, B's key columns (with sort
  directions) are a leading prefix of A's keys and every INCLUDE column of B is covered by A. Such a pair is never
  selected together: greedy and local search skip a candidate that conflicts with the current set, the knapsack
  result drops the member of a conflicting pair whose removal costs the objective least, and the refiner repairs a
  start set before searching. Both candidates are still generated, because the narrow index can win when the
  covering one does not fit the budget or pays too much write penalty. The loser is reported as
  *subsumed by …* (`RejectedRedundant`).

### 2. HypoPG what-if simulation

The model is an estimate, so the selected set is replayed against the real planner without building anything.
On one dedicated connection (hypothetical indexes are backend-local): `hypopg_reset()`, baseline `EXPLAIN` for every
query, `hypopg_create_index()` for the set, `EXPLAIN` again, then one isolated pass per index to attribute the
cost reduction, and `hypopg_reset()` in `finally`. Parameterised statements (`$1`) are planned generically with
`PREPARE` + `plan_cache_mode = force_generic_plan`. The report shows which hypothetical index the planner actually
picked; an index the planner ignores is a modelling error made visible.

### 3. Shadow DB validation

Planner cost is still not time. The shadow benchmark runs on `shadow_db`, an isolated copy, never on the analysed
database. It validates every statement, then runs warm-up + N × `EXPLAIN (ANALYZE, BUFFERS)` and takes the median
time and shared hit/read blocks. It then builds the indexes for real (plain `CREATE INDEX` under a
`statement_timeout`, size from `pg_relation_size`, build time), measures again and drops every index it created, also on failure or
cancellation. Writes run in rolled-back transactions. A single job streams the whole pipeline over SignalR:
advisor 0–20 %, HypoPG 20–40 %, shadow 40–100 %.

## Benchmark: e-commerce template on 1M orders

Measured on 2026-12-03 with the dashboard's *E-Ticaret 1M Satır Darboğazı* template. Setup: the seeded dataset
(1M orders, 2M order items, 50k customers), PostgreSQL 16.15, HypoPG 1.4.0, 4 vCPUs, default `postgresql.conf`,
256 MB index budget, write penalty weight 1. Each query ran 5 measured times after 1 warm-up, and the table shows
the median.

**Baseline schema.** The seeded tables have primary keys (and `products.sku UNIQUE`) and foreign-key constraints,
but **no secondary indexes**: `orders.customer_id`, `orders.status`, `orders.created_at` and `customers.email` are
unindexed. PostgreSQL does not index foreign-key columns automatically. Against this baseline, *any* sensible index
on the hot lookups gives a large speed-up, so the −99.83 % mostly shows how bad the starting point is. The
advisor-specific results are which 3 of 15 candidates it picks under the budget and write penalty, which ones it
rejects as subsumed, and how close the model's prediction (−92.6 %) comes to the measurement.

| Level | Workload change | What it is |
|---|---:|---|
| Cost model (`WorkloadCostModel`) | −92.6 % | Prediction used for selection, in planner cost units |
| HypoPG what-if | −99.95 % | Real planner, hypothetical indexes, cost units |
| Shadow DB `EXPLAIN ANALYZE` | −99.83 % (22.54 s → 39.15 ms / h) | Measured median execution time, indexes really built |


| Query (frequency / h) | Before | After | Speedup | Shared blocks |
|---|---:|---:|---:|---:|
| `orders WHERE customer_id = 4242 ORDER BY created_at DESC LIMIT 20` (800) | 21.20 ms | 0.020 ms | 1060× | 8 314 → 4 |
| `orders WHERE status = 'paid' AND created_at >= … ORDER BY … LIMIT 50` (200) | 25.41 ms | 0.029 ms | 876× | 8 314 → 4 |
| `customers WHERE email = …` (300) | 1.60 ms | 0.014 ms | 114× | 528 → 4 |
| `UPDATE orders SET status = 'shipped' WHERE id = …` (150) | 0.041 ms | 0.035 ms | 1.2× | 15 → 21 |
| `INSERT INTO orders …` (100) | 0.101 ms | 0.079 ms | 1.3× | 3 → 9 |
| **Frequency-weighted workload time per hour** | **22.54 s** | **39.15 ms** | **−99.83 %** | |

* The advisor selected 3 of 15 candidates (117.5 MB in total): `orders(customer_id, created_at DESC) INCLUDE (…)`,
  `orders(status, created_at) INCLUDE (id, total)` and `customers(email) INCLUDE (country, id, segment)`. The cost
  model predicted −92.6 % and the HypoPG planner −99.95 %. The plain `customers(email)` and `orders(customer_id)`
  candidates are rejected as *subsumed* by the covering indexes.
* Sub-millisecond write timings are within run-to-run noise; the cost of the indexes shows in the shared blocks
  each write touches (15 → 21 and 3 → 9), which is the write penalty the model charges.
* The timings come from the plan tree shown in the dashboard: `Parallel Seq Scan` + `Sort` before, and a single
  `Index Only Scan` on `(customer_id, created_at DESC) INCLUDE (…)` after.

![Benchmark analytics](docs/screenshots/benchmark-charts.png)

## Limitations & Threats to Validity

* **Synthetic workload.** The data comes from a deterministic generator with Zipf (s = 0.9) customer and product skew
  and Pareto prices. Query frequencies are set by the template, not taken from `pg_stat_statements` on a real
  system. Real workloads have different skew, correlation between columns and query mixes, and the advisor's
  choices depend directly on them.
* **Weak baseline.** The benchmark starts from primary keys only (see above). The headline percentage would be much
  smaller against a schema a DBA had already indexed. That case is not benchmarked yet.
* **Single-node shadow, no concurrency.** `target_db` and `shadow_db` run on the same PostgreSQL instance, so they
  share CPU, I/O and `shared_buffers`. Each statement runs alone, and benchmarks are serialised. Lock contention,
  concurrent writers, autovacuum interference and replication are not measured. Production latency under load can
  differ a lot.
* **Warm cache.** One warm-up run precedes 5 measured runs, so the medians mostly reflect a warm buffer cache.
  Shared read vs. hit blocks are reported, but cold-cache (first-touch) latency and OS page cache effects are not
  isolated. Tables much larger than RAM or `shared_buffers` would shift both the before and the after numbers.
* **Writes are measured on single statements.** Sub-millisecond write timings are within noise. The write penalty
  is shown through extra blocks touched (15 → 21, 3 → 9), not through sustained write throughput, WAL volume or
  index bloat over time.
* **Model assumptions.** The cost model uses default planner cost constants and a global HOT success rate (0.9),
  not per-table fill factor or observed `n_tup_hot_upd`. Selection reaches a local optimum (greedy and knapsack-DP
  start points, then local search), not a proven global one.
* **One machine, one run.** 4 vCPUs and a default `postgresql.conf`. Each result is from a single benchmark run on
  2026-12-03, with no repeated runs or confidence intervals across machines.

## Design decisions

Architecture Decision Records in [`docs/adr/`](docs/adr/):

- [ADR 001: Write-penalty, HOT-aware cost model under a storage budget](docs/adr/001-write-penalty-and-hot-aware-cost-model.md)
- [ADR 002: Index subsumption rule and multi-strategy selection](docs/adr/002-index-subsumption-and-knapsack-selection.md)
- [ADR 003: Validate on a shadow database, not HypoPG alone](docs/adr/003-shadow-db-validation-over-hypopg-alone.md)

## Dashboard

| | |
|---|---|
| ![Query plan before](docs/screenshots/query-plan-before.png) | ![Query plan after](docs/screenshots/query-plan-after.png) |
| **Plan canvas** (React Flow): operator, estimated vs actual rows with 10× / 100× misestimate badges, cost, exclusive time, rows removed by filters; *before / after* toggle | Same query after the recommended index: one `Index Only Scan` |
| ![Root-cause drawer](docs/screenshots/root-cause-drawer.png) | ![Index candidates](docs/screenshots/index-candidates.png) |
| **Root-cause drawer**: rule-based or LLM root causes and query rewrite suggestions, grounded in the plan | **Candidates**: read gain, write penalty, net benefit, size and the decision with its reason, including *subsumed by …* |
| ![Live pipeline](docs/screenshots/live-pipeline.png) | ![Data seeder](docs/screenshots/data-seeder.png) |
| **Live pipeline** over SignalR (`benchmark.progress`) | **One-click demo data**: 7.1M rows in 6.4 s |

Stack: React 18, TypeScript (`strict`, `noUncheckedIndexedAccess`, `exactOptionalPropertyTypes`), Vite, Tailwind,
`@xyflow/react`, Recharts, `@microsoft/signalr`, `lucide-react`. ESLint runs `strictTypeChecked` with
`--max-warnings 0`, and Vitest covers the plan parser, the tree layout, pipeline mapping, chart data and the
API client.

## Demo data seeder

`POST /api/v1/database/seed` (or the **Load demo data** button, or `QueryMind:Seeder:SeedOnStartup`) creates
`customers`, `products`, `orders`, `order_items` and `event_log` with a deterministic generator:

* **Zipf**-distributed customer activity (s = 0.9) and product popularity. A few customers place most orders and a
  few products sell most units, which is what makes planner misestimates and covering indexes interesting.
* **Pareto**-distributed product prices; order totals are the exact sum of their lines.
* Weighted categorical columns (country, segment, order status, event type) and Zipf-skewed `event_log` tenants.

Rows are streamed with Npgsql binary `COPY … FROM STDIN (FORMAT BINARY)`, one connection per table, into the target
and shadow databases concurrently. Each table has its own seeded random stream, so both databases receive identical
data without a clone step. Keys are built after the load, and `VACUUM (ANALYZE)` sets the visibility map and
statistics. Scale 1 means ~3.56M rows per database; `scale` ranges from 0.001 to 5.

## Repository layout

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
│   │   ├── Advisor                 # IndexAdvisor (end-to-end pipeline, per-candidate decisions)
│   │   ├── Seeding                 # Zipf / Pareto distributions, deterministic demo dataset generator
│   │   ├── Explanations            # RuleBasedPlanAnalyzer, SqlRewriteAdvisor, IPlanExplanationProvider
│   │   ├── Simulation / Benchmarking # IWhatIfSimulator, IShadowBenchmarkRunner contracts + reports
│   │   └── Live                    # LiveWorkloadAdvisor (capture plans + stats → advise → verify)
│   ├── QueryMind.Infrastructure
│   │   ├── Postgres                # Npgsql data sources (target/shadow), EXPLAIN capture, pg_stats reader
│   │   ├── HypoPg                  # HypoPgWhatIfSimulator
│   │   ├── Benchmarking            # ShadowBenchmarkRunner
│   │   ├── Ai                      # Anthropic SDK + OpenAI clients, hybrid provider, grounded prompt
│   │   ├── Seeding                 # PostgresDemoDataSeeder (binary COPY into target + shadow)
│   │   └── Persistence             # SqliteReportStore (report history)
│   └── QueryMind.Api               # Controllers, SignalR hub, background jobs, API key/JWT, rate limiting
├── web                             # React 18 + TypeScript dashboard (Vite, Tailwind, React Flow, Recharts)
├── docker/postgres                 # postgres:16 + postgresql-16-hypopg image, target_db + shadow_db init
├── docker-compose.yml              # postgres + api + web (nginx), health-checked
├── .github/workflows/ci.yml        # .NET + PostgreSQL/HypoPG service, web lint/test/build, Docker smoke test
├── scripts                         # clone-target-to-shadow.sh, seed-demo.sh (SQL-only alternative to the seeder)
└── tests
    ├── QueryMind.Domain.Tests
    ├── QueryMind.Application.Tests # realistic PG16 EXPLAIN fixtures under Fixtures/
    ├── QueryMind.Infrastructure.Tests # LLM clients (stubbed HTTP), hybrid fallback, SQLite store, options
    ├── QueryMind.Api.Tests         # WebApplicationFactory: auth, rate limits, jobs, problem details
    └── QueryMind.IntegrationTests  # real PostgreSQL 16 + HypoPG: simulator, shadow benchmark, API + SignalR E2E
```


## The engine, step by step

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
5. **What-if costing** — `AnalyticalCostEstimator` prices each access/candidate pair, including
   parameterised lookups (model details under [Write-penalty cost function](#1-write-penalty-cost-function)).
6. **Write penalty** — `WritePenaltyModel` charges per-tuple B-tree maintenance and VACUUM cleanup
   amortised over an autovacuum cycle, HOT-aware for UPDATEs.
7. **Select** — greedy, knapsack DP and local search maximise `Net(S)` under the storage budget; the
   engine keeps the best result and reports every strategy's trace for explainability.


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
| GET/POST | `/api/v1/database/seed` | Demo dataset status / load it as a background job (`seed.progress`) |

**SignalR** hub `/hubs/progress` (API key via `X-Api-Key`/`api_key`, or JWT via `access_token`): call
`Subscribe(jobId)` and receive `simulation.progress` / `benchmark.progress` / `seed.progress` (percent, stage, message),
`job.completed` and `job.failed`. Rate limiting is per client: a global fixed window, a stricter `heavy` policy for
simulations, benchmarks and live analysis, and a per-IP limit on token issuance (429 + `Retry-After`).

## Development

```bash
# backend: TreatWarningsAsErrors + latest-recommended analyzers
dotnet build -c Release
dotnet test  -c Release

# integration tests against a PostgreSQL 16 server with the hypopg extension available
export QUERYMIND_TEST_POSTGRES="Host=localhost;Username=postgres;Password=postgres;Database=postgres"
dotnet test -c Release tests/QueryMind.IntegrationTests

# API in Development (demo sessions on, CORS for the Vite dev server)
cd src/QueryMind.Api && ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 dotnet run

# dashboard: proxies /api and /hubs to QUERYMIND_API_URL (default http://localhost:5080)
cd web && npm ci && npm run dev          # http://localhost:5173
npm run lint && npm test && npm run build
```

Integration tests create and drop their own databases and are skipped when `QUERYMIND_TEST_POSTGRES` is not set.
CI ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)) runs on every push:

1. .NET build and all tests against a PostgreSQL 16 service container with HypoPG installed. Skipped integration
   tests fail the build.
2. Web lint, tests and build.
3. `docker compose build`, `docker compose up --wait` and a smoke test through nginx: health, demo token, both
   databases reachable with HypoPG, startup seeding finished.

## License

[MIT](LICENSE) © 2026 İbrahim Berkay Tunçdemir
