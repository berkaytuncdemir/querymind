import type { BenchmarkReport, CandidateScore } from '../api/types';

/** Per-query median execution time before/after, for the latency comparison chart. */
export interface LatencyRow {
  queryId: string;
  before: number;
  after: number;
  speedup: number | null;
  isWrite: boolean;
}

/** One bar per query and phase, split into shared-buffer hits and reads. */
export interface BlocksRow {
  label: string;
  queryId: string;
  phase: 'before' | 'after';
  hit: number;
  read: number;
}

export interface IndexPoint {
  index: string;
  definition: string;
  table: string;
  sizeMb: number;
  netBenefit: number;
  selected: boolean;
}

/** Log axes cannot show 0; sub-microsecond medians are clamped to this floor. */
export const MIN_LATENCY_MS = 0.001;

export function latencyRows(report: BenchmarkReport): LatencyRow[] {
  return report.queries.map((q) => ({
    queryId: q.queryId,
    before: Math.max(q.before.medianExecutionMs, MIN_LATENCY_MS),
    after: Math.max(q.after.medianExecutionMs, MIN_LATENCY_MS),
    speedup: q.speedup,
    isWrite: q.isWrite,
  }));
}

export function blocksRows(report: BenchmarkReport): BlocksRow[] {
  return report.queries.flatMap((q) => [
    { label: `${q.queryId} · before`, queryId: q.queryId, phase: 'before' as const, hit: q.before.sharedHitBlocks, read: q.before.sharedReadBlocks },
    { label: `${q.queryId} · after`, queryId: q.queryId, phase: 'after' as const, hit: q.after.sharedHitBlocks, read: q.after.sharedReadBlocks },
  ]);
}

const MB = 1024 * 1024;

/** Size vs net benefit of every scored candidate; only positive-benefit candidates fit a cost/benefit plot. */
export function indexPoints(candidates: CandidateScore[]): IndexPoint[] {
  return candidates
    .filter((c) => c.netBenefit > 0)
    .map((c) => ({
      index: c.index,
      definition: c.definition,
      table: c.table,
      sizeMb: c.sizeBytes / MB,
      netBenefit: c.netBenefit,
      selected: c.selected,
    }));
}
