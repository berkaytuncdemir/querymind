import { describe, expect, it } from 'vitest';
import type { BenchmarkReport, CandidateScore } from '../api/types';
import { blocksRows, indexPoints, latencyRows, MIN_LATENCY_MS } from './chartData';

const report = {
  queries: [
    {
      queryId: 'by-customer',
      isWrite: false,
      speedup: 1100,
      before: { medianExecutionMs: 21.3, sharedHitBlocks: 4000, sharedReadBlocks: 4063 },
      after: { medianExecutionMs: 0, sharedHitBlocks: 4, sharedReadBlocks: 0 },
    },
  ],
} as unknown as BenchmarkReport;

describe('chart data', () => {
  it('clamps zero latencies for the log axis', () => {
    expect(latencyRows(report)).toEqual([{ queryId: 'by-customer', before: 21.3, after: MIN_LATENCY_MS, speedup: 1100, isWrite: false }]);
  });

  it('emits a before and an after bar per query', () => {
    expect(blocksRows(report)).toEqual([
      { label: 'by-customer · before', queryId: 'by-customer', phase: 'before', hit: 4000, read: 4063 },
      { label: 'by-customer · after', queryId: 'by-customer', phase: 'after', hit: 4, read: 0 },
    ]);
  });

  it('plots only candidates with a positive net benefit, in MB', () => {
    const candidate = (index: string, netBenefit: number, selected: boolean) =>
      ({ index, definition: index, table: 'orders', sizeBytes: 2 * 1024 * 1024, netBenefit, selected }) as unknown as CandidateScore;
    const points = indexPoints([candidate('a', 10, true), candidate('b', -5, false), candidate('c', 3, false)]);
    expect(points.map((p) => [p.index, p.sizeMb, p.selected])).toEqual([
      ['a', 2, true],
      ['c', 2, false],
    ]);
  });
});
