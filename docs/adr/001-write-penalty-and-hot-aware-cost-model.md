# ADR 001: Write-penalty, HOT-aware cost model under a storage budget

**Status:** Accepted

## Context

Most index advisors rank candidates by read benefit alone. On a real OLTP table that can make things worse: every new B-tree index taxes every INSERT and DELETE. Worse, an index on a column that an UPDATE modifies turns that UPDATE from a heap-only (HOT) update into a non-HOT update. A non-HOT update must insert into *every* index on the table. So the cost of a configuration is not the sum of per-index costs.

Two indexes that serve the same scan are also substitutes: only the better one helps that scan. Disk is finite, so the advisor has to choose within a storage budget.

## Decision

The objective, implemented in `WorkloadCostModel`, is:

```
Net(S) = Σ_q f_q · Σ_{a ∈ scans(q)} max_{i ∈ S} benefit(a, i)  −  λ · Σ_w f_w · [ M_w(E ∪ S) − M_w(E) ]
subject to Σ size(i) ≤ budget
```

- **Read gain:** `benefit(a, i)` comes from `AnalyticalCostEstimator`. It mirrors PostgreSQL's `costsize.c` / `btcostestimate` and takes the max over `S`, so indexes on the same scan are substitutes, not additive.
- **Write penalty:** `WritePenaltyModel` computes the per-tuple maintenance cost (`IndexMaintenanceCost`) from:
  - descent CPU (`log2(rows)` operator costs)
  - leaf write-back interpolated by `correlation²` (monotonic keys share the rightmost leaf, random keys dirty a new page)
  - amortised page splits (random inserts split about twice as often)
  - WAL bytes
  - VACUUM cleanup, amortised over one autovacuum cycle
- **HOT awareness:** `WritePenaltyModel.StatementCost` charges an UPDATE `rows × P(non-HOT) × Σ (insert + cleanup)` over *all* maintained indexes. `P(non-HOT)` is 1 if any index contains an updated column. Otherwise it is `1 − HotUpdateSuccessRate` (default 0.9, which allows for full pages).
- **Penalty measured against existing indexes:** the penalty is `M_w(E ∪ S) − M_w(E)`, the marginal cost over the indexes `E` that already exist. A new index that breaks HOT is therefore also charged for the existing indexes it drags into every UPDATE.
- **Tunable parameters:** `WriteCostParameters` holds them, with PostgreSQL-shaped defaults: `autovacuum_vacuum_scale_factor` 0.2, threshold 50, 3 pages per split, 50 B WAL overhead per tuple. `λ`, the write penalty weight (0–10, default 1), is a dashboard slider.

## Consequences

- The advisor can reject an index with a large read gain because its write penalty is larger. The reason is reported per candidate.
- The objective is non-additive in both terms. Exact optimization is impractical, which leads to the heuristic selection strategy in [ADR 002](002-index-subsumption-and-knapsack-selection.md).
- The model is an estimate built from planner statistics, not measurements. On the 1M-order benchmark it predicted −92.6% while the shadow DB measured −99.83%. That gap is why every recommendation is validated ([ADR 003](003-shadow-db-validation-over-hypopg-alone.md)).
- Write costs are in planner cost units, the same scale as read costs, so they can be subtracted directly. Neither is wall-clock time.
- `HotUpdateSuccessRate` is a global constant. Per-table fill factor and the real HOT ratio from `pg_stat_user_tables.n_tup_hot_upd` are not used yet.
