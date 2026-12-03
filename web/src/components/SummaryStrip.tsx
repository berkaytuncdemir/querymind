import type { ReactNode } from 'react';
import type { BenchmarkReport, LiveAdvisorResponse } from '../api/types';
import { formatBytes, formatCompact, formatMs, formatPercent, formatSpeedup } from '../lib/format';
import { cx } from '../lib/cx';

interface Kpi {
  label: string;
  value: ReactNode;
  hint: string;
  tone?: string;
}

function summarize(analysis: LiveAdvisorResponse | null, benchmark: BenchmarkReport | null): Kpi[] {
  const advisor = benchmark?.advisor ?? analysis?.advisor ?? null;
  const whatIf = benchmark?.whatIf ?? analysis?.verification ?? null;
  const kpis: Kpi[] = [];

  if (advisor) {
    kpis.push({
      label: 'Model cost reduction',
      value: formatPercent(advisor.improvementPercent),
      hint: `${formatCompact(advisor.baselineWorkloadCost)} → ${formatCompact(advisor.optimizedWorkloadCost)} · ${advisor.winningStrategy}`,
      tone: 'text-cyan-300',
    });
    kpis.push({
      label: 'Indexes selected',
      value: `${String(advisor.recommendations.length)} / ${String(advisor.candidates.length)}`,
      hint: `write penalty ${formatCompact(advisor.writePenalty)}`,
    });
  }

  if (whatIf) {
    kpis.push({
      label: 'HypoPG planner cost',
      value: formatPercent(whatIf.improvementPercent),
      hint: `${formatBytes(whatIf.totalHypotheticalSizeBytes)} hypothetical · HypoPG ${whatIf.hypoPgVersion}`,
      tone: 'text-violet-300',
    });
  }

  if (benchmark) {
    const before = benchmark.weightedBeforeMs;
    const after = benchmark.weightedAfterMs;
    kpis.push({
      label: 'Weighted workload time / h',
      value: (
        <>
          {formatMs(before)} <span className="text-slate-600">→</span> {formatMs(after)}
        </>
      ),
      hint: `measured on the shadow DB · ${formatSpeedup(after > 0 ? before / after : null)} faster · ${formatPercent(benchmark.improvementPercent)} less time`,
      tone: 'text-emerald-300',
    });
    kpis.push({
      label: 'Shadow DB indexes',
      value: formatBytes(benchmark.totalIndexSizeBytes),
      hint: benchmark.allCreatedIndexesDropped ? 'built, measured and dropped' : 'some indexes were left on the shadow DB',
    });
  }

  return kpis;
}

export function SummaryStrip({ analysis, benchmark }: { analysis: LiveAdvisorResponse | null; benchmark: BenchmarkReport | null }) {
  const kpis = summarize(analysis, benchmark);
  if (kpis.length === 0) return null;

  return (
    <div className="grid grid-cols-2 gap-3 lg:grid-cols-5" data-testid="summary">
      {kpis.map((kpi) => (
        <div key={kpi.label} className="rounded-xl border border-surface-700 bg-surface-900/80 px-4 py-3">
          <div className="text-[10.5px] font-semibold uppercase tracking-wider text-slate-500">{kpi.label}</div>
          <div className={cx('mt-1 whitespace-nowrap font-mono text-xl font-semibold', kpi.tone ?? 'text-slate-100')}>{kpi.value}</div>
          <div className="mt-0.5 truncate text-[11px] text-slate-500" title={kpi.hint}>
            {kpi.hint}
          </div>
        </div>
      ))}
    </div>
  );
}
