import { Activity, CheckCircle2, Circle, Loader2, Square, XCircle } from 'lucide-react';
import type { JobSnapshot, JobState } from '../api/types';
import type { ProgressEvent } from '../hooks/useJobProgress';
import { PIPELINE_PHASES, phaseOf, phaseStatus, type PhaseStatus } from '../lib/pipeline';
import { Badge, Button, Panel } from './ui';
import { cx } from '../lib/cx';

const STATE_TONE: Record<JobState, 'neutral' | 'cyan' | 'emerald' | 'rose' | 'amber'> = {
  Queued: 'neutral',
  Running: 'cyan',
  Succeeded: 'emerald',
  Failed: 'rose',
  Cancelled: 'amber',
};

function PhaseIcon({ status }: { status: PhaseStatus }) {
  switch (status) {
    case 'done':
      return <CheckCircle2 className="h-4 w-4 text-emerald-400" />;
    case 'active':
      return <Loader2 className="h-4 w-4 animate-spin text-cyan-300" />;
    case 'failed':
      return <XCircle className="h-4 w-4 text-rose-400" />;
    default:
      return <Circle className="h-4 w-4 text-slate-600" />;
  }
}

interface Props {
  job: JobSnapshot | null;
  events: ProgressEvent[];
  onCancel: () => void;
}

export function JobProgressPanel({ job, events, onCancel }: Props) {
  if (!job) return null;
  const running = !job.isFinished;
  const recent = events.slice(-6).reverse();
  const isSeed = job.kind === 'DataSeed';

  return (
    <Panel
      title={isSeed ? 'Data seeder' : 'Live pipeline'}
      icon={<Activity className="h-4 w-4 text-cyan-400" />}
      actions={
        <>
          <Badge tone={STATE_TONE[job.state]}>{job.state}</Badge>
          {running && (
            <Button variant="danger" className="px-2 py-0.5 text-xs" onClick={onCancel}>
              <Square className="h-3 w-3" /> Cancel
            </Button>
          )}
        </>
      }
    >
      <div className="space-y-3 px-4 py-3">
        {isSeed ? (
          <div className="rounded-lg border border-cyan-500/40 bg-cyan-500/5 px-3 py-2">
            <div className="flex items-center gap-2 text-sm font-medium text-slate-200">
              <PhaseIcon status={job.state === 'Succeeded' ? 'done' : job.isFinished ? 'failed' : 'active'} />
              Demo dataset load
            </div>
            <div className="mt-0.5 text-[11px] text-slate-500">Binary COPY into target + shadow, then keys, VACUUM ANALYZE</div>
            <div className="mt-2 h-1 overflow-hidden rounded-full bg-surface-700">
              <div className="h-full rounded-full bg-cyan-400 transition-all duration-500" style={{ width: `${job.percent.toFixed(0)}%` }} />
            </div>
          </div>
        ) : (
          <ol className="grid gap-2 sm:grid-cols-3">
            {PIPELINE_PHASES.map((phase) => {
              const status = phaseStatus(phase.id, job);
              const local =
                status === 'done' ? 100 : status === 'active' ? ((job.percent - phase.from) / (phase.to - phase.from)) * 100 : 0;
              return (
                <li
                  key={phase.id}
                  className={cx(
                    'rounded-lg border px-3 py-2',
                    status === 'active' ? 'border-cyan-500/50 bg-cyan-500/5' : 'border-surface-700 bg-surface-800/50',
                  )}
                >
                  <div className="flex items-center gap-2 text-sm font-medium text-slate-200">
                    <PhaseIcon status={status} />
                    {phase.title}
                  </div>
                  <div className="mt-0.5 text-[11px] text-slate-500">{phase.detail}</div>
                  <div className="mt-2 h-1 overflow-hidden rounded-full bg-surface-700">
                    <div
                      className={cx('h-full rounded-full transition-all duration-500', status === 'failed' ? 'bg-rose-500' : 'bg-cyan-400')}
                      style={{ width: `${Math.max(0, Math.min(100, local)).toFixed(0)}%` }}
                    />
                  </div>
                </li>
              );
            })}
          </ol>
        )}

        <div className="flex items-center gap-3 text-xs">
          <span className="font-mono text-lg font-semibold text-slate-100">{job.percent.toFixed(0)}%</span>
          <span className="min-w-0 flex-1 truncate text-slate-400">{job.error ?? job.message}</span>
        </div>

        {recent.length > 0 && (
          <ul className="space-y-1 border-t border-surface-700 pt-2 font-mono text-[11px]" aria-label="Progress events">
            {recent.map((e) => (
              <li key={`${String(e.receivedAt)}-${e.snapshot.stage}-${String(e.snapshot.percent)}`} className="flex gap-2 text-slate-500">
                <span className="w-24 shrink-0 text-slate-600">{new Date(e.receivedAt).toLocaleTimeString()}</span>
                <span className="w-20 shrink-0 text-cyan-300/80">{isSeed ? 'seed' : phaseOf(e.snapshot)}</span>
                <span className="w-32 shrink-0 text-slate-400">{e.snapshot.stage}</span>
                <span className="truncate">{e.snapshot.message}</span>
              </li>
            ))}
          </ul>
        )}
      </div>
    </Panel>
  );
}
