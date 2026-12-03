import type { JobSnapshot } from '../api/types';

/** The three phases of a shadow benchmark job, as streamed over `benchmark.progress`. */
export type PipelinePhase = 'advisor' | 'hypopg' | 'shadow';

export const PIPELINE_PHASES: readonly { id: PipelinePhase; title: string; detail: string; from: number; to: number }[] = [
  { id: 'advisor', title: 'Workload analysis', detail: 'Plan capture + index selection', from: 0, to: 20 },
  { id: 'hypopg', title: 'HypoPG simulation', detail: 'Hypothetical indexes, what-if plans', from: 20, to: 40 },
  { id: 'shadow', title: 'Shadow DB benchmark', detail: 'Build indexes, EXPLAIN ANALYZE before/after', from: 40, to: 100 },
];

const HYPOPG_STAGES = new Set(['prepare', 'baseline', 'create-hypothetical', 'what-if', 'isolate']);
const SHADOW_STAGES = new Set(['validate', 'measure-before', 'build-indexes', 'measure-after']);

/**
 * Maps a job snapshot to its pipeline phase. The server scales each phase into a fixed percent window
 * (advisor 0–20, HypoPG 20–40, shadow 40–100); stage names disambiguate the shared boundaries.
 */
export function phaseOf(snapshot: Pick<JobSnapshot, 'percent' | 'stage'>): PipelinePhase {
  const { percent, stage } = snapshot;
  if (SHADOW_STAGES.has(stage) || percent > 40) return 'shadow';
  if (HYPOPG_STAGES.has(stage) || percent > 20) return 'hypopg';
  return 'advisor';
}

export type PhaseStatus = 'pending' | 'active' | 'done' | 'failed';

export function phaseStatus(phase: PipelinePhase, job: JobSnapshot | null): PhaseStatus {
  if (!job) return 'pending';
  if (job.state === 'Succeeded') return 'done';
  const order = PIPELINE_PHASES.findIndex((p) => p.id === phase);
  const current = PIPELINE_PHASES.findIndex((p) => p.id === phaseOf(job));
  if (order < current) return 'done';
  if (order > current) return 'pending';
  if (job.state === 'Failed' || job.state === 'Cancelled') return 'failed';
  return job.state === 'Queued' ? 'pending' : 'active';
}
