import { Bot, Cpu, Database, Lightbulb, Loader2, Wand2, X } from 'lucide-react';
import { useEffect, type ReactNode } from 'react';
import type { CandidateScore, FindingSeverity, PlanExplanation, WhatIfIndex } from '../api/types';
import { formatBytes, formatCompact } from '../lib/format';
import { DECISION_LABEL } from '../lib/decisions';
import type { PlanComparison } from './QueryPlanCanvas';
import { Badge, Button, ErrorNote, SqlBlock } from './ui';

export type DrawerTarget =
  | {
      kind: 'query';
      comparison: PlanComparison;
      loading: boolean;
      explanation: PlanExplanation | null;
      error: string | null;
    }
  | {
      kind: 'index';
      candidate: CandidateScore;
      hypoPg: WhatIfIndex | null;
    };

const SEVERITY_TONE: Record<FindingSeverity, 'rose' | 'amber' | 'sky'> = {
  Critical: 'rose',
  Warning: 'amber',
  Info: 'sky',
};

export function ExplainDrawer({ target, onClose }: { target: DrawerTarget | null; onClose: () => void }) {
  useEffect(() => {
    if (!target) return undefined;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
    };
  }, [target, onClose]);

  if (!target) return null;

  return (
    <div className="fixed inset-0 z-40 flex justify-end">
      <button type="button" aria-label="Close panel" className="absolute inset-0 bg-black/50 backdrop-blur-[1px]" onClick={onClose} />
      <aside
        role="dialog"
        aria-modal="true"
        aria-label={target.kind === 'query' ? 'Root-cause analysis' : 'Index details'}
        className="relative flex h-full w-full max-w-xl animate-slide-in flex-col border-l border-surface-600 bg-surface-900 shadow-2xl"
      >
        <header className="flex items-center justify-between gap-3 border-b border-surface-700 px-5 py-3">
          <div className="min-w-0">
            <div className="text-[11px] font-semibold uppercase tracking-wider text-slate-500">
              {target.kind === 'query' ? 'Root-cause analysis' : 'Index candidate'}
            </div>
            <div className="truncate font-mono text-sm text-slate-100">
              {target.kind === 'query' ? target.comparison.queryId : target.candidate.index}
            </div>
          </div>
          <Button variant="ghost" className="px-2" onClick={onClose} aria-label="Close">
            <X className="h-4 w-4" />
          </Button>
        </header>
        <div className="flex-1 space-y-5 overflow-y-auto px-5 py-4">
          {target.kind === 'query' ? <QueryAnalysis target={target} /> : <IndexDetails candidate={target.candidate} hypoPg={target.hypoPg} />}
        </div>
      </aside>
    </div>
  );
}

function QueryAnalysis({ target }: { target: Extract<DrawerTarget, { kind: 'query' }> }) {
  const { comparison, loading, explanation, error } = target;
  return (
    <>
      <Section title="Query">
        <SqlBlock sql={comparison.sql} />
      </Section>
      {loading && (
        <div className="flex items-center gap-2 text-sm text-slate-400">
          <Loader2 className="h-4 w-4 animate-spin text-violet-300" /> Analysing the plan…
        </div>
      )}
      {error && <ErrorNote message={error} />}
      {explanation && (
        <>
          <div className="flex flex-wrap items-center gap-2">
            <Badge tone={explanation.isAiGenerated ? 'violet' : 'neutral'}>
              {explanation.isAiGenerated ? <Bot className="h-3 w-3" /> : <Cpu className="h-3 w-3" />}
              {explanation.provider}
            </Badge>
            {explanation.fallbackReason && (
              <Badge tone="amber" title={explanation.fallbackReason}>
                rule-based fallback
              </Badge>
            )}
          </div>
          <p className="text-sm leading-relaxed text-slate-300">{explanation.summary}</p>

          <Section title="Root causes" icon={<Lightbulb className="h-3.5 w-3.5" />}>
            {explanation.rootCauses.length === 0 ? (
              <p className="text-xs text-slate-500">No bottleneck detected in this plan.</p>
            ) : (
              <ul className="space-y-2.5">
                {explanation.rootCauses.map((cause, i) => (
                  <li key={`${cause.code}-${String(i)}`} className="rounded-lg border border-surface-700 bg-surface-800/60 p-3">
                    <div className="mb-1 flex items-center gap-2">
                      <Badge tone={SEVERITY_TONE[cause.severity]}>{cause.severity}</Badge>
                      <span className="text-sm font-medium text-slate-100">{cause.title}</span>
                    </div>
                    <p className="text-xs leading-relaxed text-slate-400">{cause.explanation}</p>
                    {cause.recommendation && <p className="mt-1.5 text-xs leading-relaxed text-cyan-200/90">→ {cause.recommendation}</p>}
                  </li>
                ))}
              </ul>
            )}
          </Section>

          <Section title="Query rewrite suggestions" icon={<Wand2 className="h-3.5 w-3.5" />}>
            {explanation.rewrites.length === 0 ? (
              <p className="text-xs text-slate-500">The query is already in a planner-friendly shape.</p>
            ) : (
              <ul className="space-y-3">
                {explanation.rewrites.map((rewrite, i) => (
                  <li key={`${rewrite.title}-${String(i)}`} className="space-y-1.5">
                    <div className="flex items-center gap-2 text-sm font-medium text-slate-100">
                      {rewrite.title}
                      {rewrite.isDdl && <Badge tone="emerald">DDL</Badge>}
                    </div>
                    <SqlBlock sql={rewrite.sql} />
                    <p className="text-xs leading-relaxed text-slate-400">{rewrite.rationale}</p>
                  </li>
                ))}
              </ul>
            )}
          </Section>
        </>
      )}
    </>
  );
}

function IndexDetails({ candidate, hypoPg }: { candidate: CandidateScore; hypoPg: WhatIfIndex | null }) {
  const decision = DECISION_LABEL[candidate.decision];
  return (
    <>
      <div className="flex flex-wrap items-center gap-2">
        <Badge tone={decision.tone}>{decision.label}</Badge>
        <span className="text-xs text-slate-400">{decision.reason}</span>
      </div>
      {candidate.subsumedBy && (
        <p className="rounded-lg border border-sky-500/30 bg-sky-500/5 px-3 py-2 text-xs text-sky-200">
          Subsumed by the selected index <span className="font-mono">{candidate.subsumedBy}</span>: its key columns start with this
          index's keys and it stores every column this index stores, so building both would only add write and storage cost.
        </p>
      )}
      <Section title="DDL">
        <SqlBlock sql={candidate.createIndexSql} />
      </Section>
      <div className="grid grid-cols-2 gap-2">
        <Metric label="Read gain" value={formatCompact(candidate.readGain)} tone="text-emerald-300" />
        <Metric label="Write penalty" value={formatCompact(candidate.writePenalty)} tone="text-rose-300" />
        <Metric label="Net cost-benefit" value={formatCompact(candidate.netBenefit)} tone="text-cyan-300" />
        <Metric label="Net / MB" value={formatCompact(candidate.netBenefitPerMegabyte)} tone="text-slate-200" />
        <Metric label="Estimated size" value={formatBytes(candidate.sizeBytes)} tone="text-slate-200" />
        <Metric label="Table" value={candidate.table} tone="text-slate-200" />
      </div>
      <Section title="Why it was generated">
        <p className="text-xs text-slate-400">
          Origin: <span className="font-mono text-slate-300">{candidate.origins}</span> · from{' '}
          <span className="font-mono text-slate-300">{candidate.sourceQueryIds.join(', ')}</span>
        </p>
      </Section>
      {hypoPg && (
        <Section title="HypoPG verification" icon={<Database className="h-3.5 w-3.5" />}>
          <div className="space-y-1 text-xs text-slate-400">
            <p>
              {hypoPg.usedByPlanner ? (
                <>
                  The planner used <span className="font-mono text-slate-300">{hypoPg.hypotheticalName}</span> for{' '}
                  <span className="font-mono text-slate-300">{hypoPg.usedByQueryIds.join(', ')}</span>.
                </>
              ) : (
                'The planner did not pick this hypothetical index for any query.'
              )}
            </p>
            <p>
              Isolated weighted cost reduction:{' '}
              <span className="font-mono text-emerald-300">{formatCompact(hypoPg.isolatedWeightedCostReduction)}</span> · HypoPG size{' '}
              <span className="font-mono text-slate-300">{formatBytes(hypoPg.estimatedSizeBytes)}</span>
            </p>
          </div>
        </Section>
      )}
    </>
  );
}

function Section({ title, icon, children }: { title: string; icon?: ReactNode; children: ReactNode }) {
  return (
    <section className="space-y-2">
      <h3 className="flex items-center gap-1.5 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
        {icon}
        {title}
      </h3>
      {children}
    </section>
  );
}

function Metric({ label, value, tone }: { label: string; value: string; tone: string }) {
  return (
    <div className="rounded-lg border border-surface-700 bg-surface-800/60 px-3 py-2">
      <div className="text-[10px] uppercase tracking-wider text-slate-500">{label}</div>
      <div className={`truncate font-mono text-sm ${tone}`}>{value}</div>
    </div>
  );
}
