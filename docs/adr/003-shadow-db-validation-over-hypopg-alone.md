# ADR 003: Validate on a shadow database, not HypoPG alone

**Status:** Accepted

## Context

QueryMind's own cost model is an estimate. HypoPG improves on it by asking the real PostgreSQL planner what it *would* do if an index existed, without building anything. But a planner estimate is still planner cost, not time. It does not show:

- the real heap-fetch pattern, or how much of the index-only visibility advantage is realized
- buffer behaviour
- build time and real on-disk size
- the extra pages each write touches

An advisor that reports "−99.95% (planner)" as its result is grading itself with another estimate.

## Decision

Every recommendation is checked at three levels, and all three numbers are reported side by side:

1. **Cost model** (`WorkloadCostModel`): the prediction used for selection.
2. **HypoPG what-if** (`HypoPgWhatIfSimulator`): hypothetical indexes are backend-local, so the simulation runs on one dedicated connection. It calls `hypopg_reset()`, runs a baseline `EXPLAIN` for each query, calls `hypopg_create_index` for the set, runs `EXPLAIN` again plus one isolated pass per index for attribution, and calls `hypopg_reset()` in `finally`. The report shows which hypothetical index the planner actually chose.
3. **Shadow benchmark** (`ShadowBenchmarkRunner`), on `shadow_db`, never on the analysed database:
   - validates every statement and refuses `$n` parameters, because statements are executed
   - runs warm-up + N × `EXPLAIN (ANALYZE, BUFFERS, VERBOSE, FORMAT JSON)` and keeps the median execution time, planning time and shared hit/read blocks
   - builds the indexes for real with a plain `CREATE INDEX` under `SET statement_timeout` (`IndexBuildTimeoutSeconds`), records `pg_relation_size` and build time, and measures again. An index that already exists under the same name is reused and left in place.
   - drops every index it created with `DROP INDEX IF EXISTS` in `finally`, including on failure or cancellation
   - runs data-modifying statements inside transactions that are rolled back (`PostgresExplain`), so the shadow data never changes
   - serializes benchmarks with a `SemaphoreSlim(1, 1)`, so two runs on the same shadow database cannot distort each other's timings

The demo seeder writes identical data to `target_db` and `shadow_db` from the same per-table seeded random streams, so no clone step is needed.

## Consequences

- The README headline is a measured number (22.54 s → 39.15 ms of weighted workload time per hour), and the two estimates are shown next to it as calibration (cost model −92.6%, HypoPG −99.95%).
- A large gap between model and measurement is a visible modelling error, not something hidden behind a single success metric.
- A benchmark costs real index builds on a full-size copy. On large tables this takes minutes and doubles storage. The 3600 s default build timeout reflects that.
- Shadow timings are only as representative as the shadow environment. See *Limitations & Threats to Validity* in the README: it runs on the same instance, with no concurrent traffic and warm caches.
