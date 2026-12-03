import type { BenchmarkReport, LiveAdvisorResponse, WorkloadQuery } from '../api/types';
import type { PlanComparison } from '../components/QueryPlanCanvas';

/** Before/after plans: measured ones from the shadow benchmark win over HypoPG estimates. */
export function buildComparisons(
  queries: WorkloadQuery[],
  analysis: LiveAdvisorResponse | null,
  benchmark: BenchmarkReport | null,
): PlanComparison[] {
  const sqlOf = (id: string) => queries.find((q) => q.id === id)?.sql ?? '';
  if (benchmark) {
    return benchmark.queries.map((q) => ({
      queryId: q.queryId,
      sql: sqlOf(q.queryId),
      source: 'benchmark',
      beforePlanJson: q.before.planJson,
      afterPlanJson: q.after.planJson,
      beforeMs: q.before.medianExecutionMs,
      afterMs: q.after.medianExecutionMs,
    }));
  }

  return (analysis?.verification?.queries ?? []).map((q) => ({
    queryId: q.queryId,
    sql: sqlOf(q.queryId),
    source: 'hypopg',
    beforePlanJson: q.baselinePlanJson,
    afterPlanJson: q.hypotheticalPlanJson,
    beforeMs: null,
    afterMs: null,
  }));
}
