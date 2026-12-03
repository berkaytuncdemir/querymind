import { describe, expect, it } from 'vitest';
import type { JobSnapshot } from '../api/types';
import { phaseOf, phaseStatus } from './pipeline';

function snapshot(percent: number, stage: string, state: JobSnapshot['state'] = 'Running'): JobSnapshot {
  return {
    id: 'job',
    kind: 'ShadowBenchmark',
    state,
    percent,
    stage,
    message: '',
    requestedBy: 'demo',
    createdAt: '2026-12-03T10:00:00Z',
    startedAt: null,
    completedAt: null,
    error: null,
    reportId: null,
    isFinished: state !== 'Running' && state !== 'Queued',
  };
}

describe('phaseOf', () => {
  it.each([
    [5, 'capture-plans', 'advisor'],
    [20, 'completed', 'advisor'],
    [20, 'prepare', 'hypopg'],
    [33, 'what-if', 'hypopg'],
    [40, 'completed', 'hypopg'],
    [40, 'validate', 'shadow'],
    [70, 'build-indexes', 'shadow'],
    [100, 'completed', 'shadow'],
  ] as const)('%d%% %s → %s', (percent, stage, phase) => {
    expect(phaseOf({ percent, stage })).toBe(phase);
  });
});

describe('phaseStatus', () => {
  it('marks earlier phases done, the current one active and later ones pending', () => {
    const job = snapshot(30, 'what-if');
    expect(phaseStatus('advisor', job)).toBe('done');
    expect(phaseStatus('hypopg', job)).toBe('active');
    expect(phaseStatus('shadow', job)).toBe('pending');
  });

  it('reports the failing phase and completes everything on success', () => {
    expect(phaseStatus('shadow', snapshot(60, 'build-indexes', 'Failed'))).toBe('failed');
    expect(phaseStatus('shadow', snapshot(100, 'completed', 'Succeeded'))).toBe('done');
    expect(phaseStatus('advisor', null)).toBe('pending');
  });
});
