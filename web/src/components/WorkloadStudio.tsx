import { DatabaseZap, FlaskConical, Gauge, LayoutTemplate, Play, Plus, Trash2, Zap } from 'lucide-react';
import type { WorkloadQuery } from '../api/types';
import { TEMPLATES, type WorkloadTemplate } from '../data/templates';
import { statementKind, type StatementKind } from '../lib/sql';
import { Badge, Button, Panel } from './ui';
import { cx } from '../lib/cx';

export interface StudioSettings {
  storageBudgetMegabytes: number;
  writePenaltyWeight: number;
}

const KIND_TONE: Record<StatementKind, 'cyan' | 'emerald' | 'amber' | 'rose' | 'neutral'> = {
  SELECT: 'cyan',
  INSERT: 'emerald',
  UPDATE: 'amber',
  DELETE: 'rose',
  OTHER: 'neutral',
};

interface Props {
  queries: WorkloadQuery[];
  settings: StudioSettings;
  activeTemplate: string | null;
  disabled: boolean;
  analyzing: boolean;
  benchmarking: boolean;
  seeding: boolean;
  datasetSeeded: boolean | null;
  onSeed: () => void;
  onQueriesChange: (queries: WorkloadQuery[]) => void;
  onSettingsChange: (settings: StudioSettings) => void;
  onTemplate: (template: WorkloadTemplate) => void;
  onAnalyze: () => void;
  onBenchmark: () => void;
}

export function WorkloadStudio(props: Props) {
  const { queries, settings, onQueriesChange, onSettingsChange } = props;
  const mix = mixByKind(queries);

  const update = (index: number, patch: Partial<WorkloadQuery>) => {
    onQueriesChange(queries.map((q, i) => (i === index ? { ...q, ...patch } : q)));
  };

  const add = () => {
    const used = new Set(queries.map((q) => q.id));
    let n = queries.length + 1;
    while (used.has(`query-${n}`)) n++;
    onQueriesChange([...queries, { id: `query-${n}`, sql: 'SELECT ', frequency: 100 }]);
  };

  return (
    <Panel title="Workload Studio" icon={<FlaskConical className="h-4 w-4 text-cyan-400" />} className="h-full">
      <div className="flex h-full flex-col">
        <div className="space-y-2 border-b border-surface-700 px-4 py-3">
          <div className="flex items-center justify-between gap-2">
            <div className="flex items-center gap-1.5 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
              <LayoutTemplate className="h-3.5 w-3.5" /> Templates
            </div>
            <button
              type="button"
              disabled={props.disabled || props.seeding}
              onClick={props.onSeed}
              title="Drops and reloads the demo tables (customers, products, orders, order_items, event_log) in the target and shadow databases with binary COPY."
              className="flex items-center gap-1 rounded-md border border-surface-600 px-2 py-0.5 text-[11px] text-slate-300 transition-colors hover:border-cyan-500/60 hover:text-cyan-200 disabled:cursor-not-allowed disabled:opacity-50"
            >
              <DatabaseZap className="h-3 w-3" />
              {props.seeding ? 'Loading…' : props.datasetSeeded ? 'Reload demo data' : 'Load demo data (3.5M rows)'}
            </button>
          </div>
          {props.datasetSeeded === false && !props.disabled && (
            <p className="rounded-md border border-amber-500/30 bg-amber-500/5 px-2 py-1.5 text-[11px] text-amber-200">
              The target database has no demo tables yet. Load the demo dataset before running a template.
            </p>
          )}
          <div className="grid gap-1.5">
            {TEMPLATES.map((template) => (
              <button
                key={template.id}
                type="button"
                onClick={() => {
                  props.onTemplate(template);
                }}
                className={cx(
                  'rounded-lg border px-3 py-2 text-left transition-colors',
                  props.activeTemplate === template.id
                    ? 'border-cyan-500/60 bg-cyan-500/10'
                    : 'border-surface-700 bg-surface-850 hover:border-surface-600',
                )}
              >
                <div className="text-[13px] font-medium text-slate-200">{template.name}</div>
                <div className="text-[11px] text-slate-500">{template.description}</div>
              </button>
            ))}
          </div>
        </div>

        <div className="space-y-4 border-b border-surface-700 px-4 py-3">
          <Slider
            label="Max Index Storage"
            value={settings.storageBudgetMegabytes}
            min={16}
            max={2048}
            step={16}
            display={`${settings.storageBudgetMegabytes} MB`}
            onChange={(v) => {
              onSettingsChange({ ...settings, storageBudgetMegabytes: v });
            }}
          />
          <Slider
            label="Write Penalty Weight"
            value={settings.writePenaltyWeight}
            min={0}
            max={5}
            step={0.1}
            display={`${settings.writePenaltyWeight.toFixed(1)}×`}
            hint={settings.writePenaltyWeight === 0 ? 'writes ignored' : settings.writePenaltyWeight > 1 ? 'write-averse' : 'modelled cost'}
            onChange={(v) => {
              onSettingsChange({ ...settings, writePenaltyWeight: v });
            }}
          />
          <div>
            <div className="mb-1 flex justify-between text-[11px] text-slate-500">
              <span>Workload mix (executions / h)</span>
              <span>{mix.total.toLocaleString('en-US')}</span>
            </div>
            <div className="flex h-2 overflow-hidden rounded-full bg-surface-800">
              {(['SELECT', 'INSERT', 'UPDATE', 'DELETE'] as const).map((kind) =>
                mix.byKind[kind] > 0 ? (
                  <div
                    key={kind}
                    title={`${kind}: ${mix.byKind[kind].toLocaleString('en-US')}`}
                    className={cx(
                      'h-full',
                      kind === 'SELECT' && 'bg-cyan-400',
                      kind === 'INSERT' && 'bg-emerald-400',
                      kind === 'UPDATE' && 'bg-amber-400',
                      kind === 'DELETE' && 'bg-rose-400',
                    )}
                    style={{ width: `${(mix.byKind[kind] / Math.max(mix.total, 1)) * 100}%` }}
                  />
                ) : null,
              )}
            </div>
          </div>
        </div>

        <div className="flex items-center justify-between px-4 pb-1 pt-3">
          <span className="text-[11px] font-semibold uppercase tracking-wider text-slate-500">Queries ({queries.length})</span>
          <Button variant="ghost" onClick={add} className="px-2 py-1 text-xs">
            <Plus className="h-3.5 w-3.5" /> Add query
          </Button>
        </div>

        <div className="min-h-0 flex-1 space-y-2.5 overflow-y-auto px-4 pb-3">
          {queries.map((query, index) => {
            const kind = statementKind(query.sql);
            return (
              <div key={index} className="rounded-lg border border-surface-700 bg-surface-850">
                <div className="flex items-center gap-2 border-b border-surface-700 px-2.5 py-1.5">
                  <Badge tone={KIND_TONE[kind]}>{kind}</Badge>
                  <input
                    value={query.id}
                    aria-label="Query id"
                    onChange={(e) => {
                      update(index, { id: e.target.value });
                    }}
                    className="min-w-0 flex-1 bg-transparent font-mono text-xs text-slate-300 focus:outline-none"
                  />
                  <label className="flex items-center gap-1 text-[11px] text-slate-500">
                    <Gauge className="h-3 w-3" />
                    <input
                      type="number"
                      min={0.01}
                      step="any"
                      value={query.frequency}
                      aria-label="Executions per hour"
                      onChange={(e) => {
                        update(index, { frequency: Number(e.target.value) });
                      }}
                      className="w-20 rounded border border-surface-600 bg-surface-900 px-1.5 py-0.5 text-right font-mono text-xs text-slate-200 focus:border-cyan-500/60 focus:outline-none"
                    />
                    /h
                  </label>
                  <button
                    type="button"
                    aria-label="Remove query"
                    onClick={() => {
                      onQueriesChange(queries.filter((_, i) => i !== index));
                    }}
                    className="rounded p-1 text-slate-600 hover:bg-rose-500/10 hover:text-rose-300"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
                <textarea
                  value={query.sql}
                  spellCheck={false}
                  aria-label={`SQL of ${query.id}`}
                  rows={Math.min(8, Math.max(3, query.sql.split('\n').length))}
                  onChange={(e) => {
                    update(index, { sql: e.target.value });
                  }}
                  className="block w-full resize-y bg-transparent px-2.5 py-2 font-mono text-[12px] leading-relaxed text-slate-300 focus:outline-none"
                />
              </div>
            );
          })}
        </div>

        <div className="grid grid-cols-2 gap-2 border-t border-surface-700 p-3">
          <Button variant="secondary" disabled={props.disabled || props.analyzing || queries.length === 0} onClick={props.onAnalyze}>
            <Zap className="h-4 w-4 text-cyan-400" />
            {props.analyzing ? 'Analyzing…' : 'Analyze + HypoPG'}
          </Button>
          <Button variant="primary" disabled={props.disabled || props.benchmarking || queries.length === 0} onClick={props.onBenchmark}>
            <Play className="h-4 w-4" />
            {props.benchmarking ? 'Running…' : 'Shadow Benchmark'}
          </Button>
        </div>
      </div>
    </Panel>
  );
}

function Slider(props: {
  label: string;
  value: number;
  min: number;
  max: number;
  step: number;
  display: string;
  hint?: string;
  onChange: (value: number) => void;
}) {
  return (
    <label className="block">
      <div className="mb-1 flex items-baseline justify-between text-xs">
        <span className="font-medium text-slate-300">{props.label}</span>
        <span className="font-mono text-cyan-300">
          {props.display}
          {props.hint && <span className="ml-1.5 font-sans text-[10px] text-slate-500">{props.hint}</span>}
        </span>
      </div>
      <input
        type="range"
        min={props.min}
        max={props.max}
        step={props.step}
        value={props.value}
        onChange={(e) => {
          props.onChange(Number(e.target.value));
        }}
        className="w-full accent-cyan-400"
      />
    </label>
  );
}

function mixByKind(queries: WorkloadQuery[]) {
  const byKind: Record<StatementKind, number> = { SELECT: 0, INSERT: 0, UPDATE: 0, DELETE: 0, OTHER: 0 };
  for (const query of queries) {
    byKind[statementKind(query.sql)] += Number.isFinite(query.frequency) ? query.frequency : 0;
  }

  return { byKind, total: Object.values(byKind).reduce((a, b) => a + b, 0) };
}
