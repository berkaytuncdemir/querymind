import { describe, expect, it } from 'vitest';
import type { BenchmarkReport, LiveAdvisorResponse, Measurement } from '../api/types';
import { buildComparisons } from './comparisons';

const queries = [{ id: 'q1', sql: 'SELECT 1', frequency: 10 }];

function measurement(ms: number, plan: string): Measurement {
  return {
    medianExecutionMs: ms,
    minExecutionMs: ms,
    maxExecutionMs: ms,
    medianPlanningMs: 0.1,
    sharedHitBlocks: 0,
    sharedReadBlocks: 0,
    sharedHitRatio: 1,
    plannerTotalCost: 1,
    indexesUsed: [],
    planJson: plan,
  };
}

describe('buildComparisons', () => {
  const analysis = {
    verification: { queries: [{ queryId: 'q1', baselinePlanJson: 'hypo-before', hypotheticalPlanJson: 'hypo-after' }] },
  } as unknown as LiveAdvisorResponse;

  it('uses HypoPG estimates when no benchmark exists', () => {
    expect(buildComparisons(queries, analysis, null)).toEqual([
      { queryId: 'q1', sql: 'SELECT 1', source: 'hypopg', beforePlanJson: 'hypo-before', afterPlanJson: 'hypo-after', beforeMs: null, afterMs: null },
    ]);
  });

  it('prefers measured shadow benchmark plans', () => {
    const benchmark = {
      queries: [{ queryId: 'q1', before: measurement(15.18, 'seq'), after: measurement(0.018, 'idx') }],
    } as unknown as BenchmarkReport;
    const [comparison] = buildComparisons(queries, analysis, benchmark);
    expect(comparison).toMatchObject({ source: 'benchmark', beforePlanJson: 'seq', afterPlanJson: 'idx', beforeMs: 15.18, afterMs: 0.018 });
  });

  it('is empty before any analysis', () => {
    expect(buildComparisons(queries, null, null)).toEqual([]);
  });
});
