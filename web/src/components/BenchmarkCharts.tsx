import { BarChart3 } from 'lucide-react';
import type { ReactNode } from 'react';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Legend,
  ResponsiveContainer,
  Scatter,
  ScatterChart,
  Tooltip,
  XAxis,
  YAxis,
  ZAxis,
  type TooltipProps,
} from 'recharts';
import type { BenchmarkReport, CandidateScore } from '../api/types';
import { blocksRows, indexPoints, latencyRows, type BlocksRow, type IndexPoint, type LatencyRow } from '../lib/chartData';
import { formatCompact, formatMs, formatNumber, formatSpeedup } from '../lib/format';
import { EmptyState, Panel } from './ui';

// Dark-surface categorical slots (validated for CVD separation on the panel surface):
// slot 1 blue = "after" / shared hit, slot 2 orange = "before" / shared read. Neutral gray = not selected.
const BLUE = '#338ced';
const ORANGE = '#e76624';
const NEUTRAL = '#64748b';
const GRID = '#1e293b';
const AXIS = '#64748b';
const TICK = { fill: '#94a3b8', fontSize: 11 };

function ChartCard({ title, subtitle, children }: { title: string; subtitle: string; children: ReactNode }) {
  return (
    <figure className="rounded-lg border border-surface-700 bg-surface-950/60 p-3">
      <figcaption className="mb-2">
        <div className="text-sm font-medium text-slate-200">{title}</div>
        <div className="text-[11px] text-slate-500">{subtitle}</div>
      </figcaption>
      <div className="h-[280px]">{children}</div>
    </figure>
  );
}

function TooltipBox({ title, rows }: { title: string; rows: [string, string, string?][] }) {
  return (
    <div className="rounded-lg border border-surface-600 bg-surface-900/95 px-3 py-2 text-xs shadow-xl">
      <div className="mb-1 font-mono text-slate-100">{title}</div>
      {rows.map(([label, value, color]) => (
        <div key={label} className="flex items-center justify-between gap-4 text-slate-400">
          <span className="flex items-center gap-1.5">
            {color && <span className="h-2 w-2 rounded-sm" style={{ background: color }} />}
            {label}
          </span>
          <span className="font-mono text-slate-200">{value}</span>
        </div>
      ))}
    </div>
  );
}

function LatencyTooltip({ active, payload }: TooltipProps<number, string>) {
  const row = payload?.[0]?.payload as LatencyRow | undefined;
  if (!active || !row) return null;
  return (
    <TooltipBox
      title={row.queryId}
      rows={[
        ['Before', formatMs(row.before), ORANGE],
        ['After', formatMs(row.after), BLUE],
        ['Speedup', formatSpeedup(row.speedup)],
      ]}
    />
  );
}

function BlocksTooltip({ active, payload }: TooltipProps<number, string>) {
  const row = payload?.[0]?.payload as BlocksRow | undefined;
  if (!active || !row) return null;
  return (
    <TooltipBox
      title={row.label}
      rows={[
        ['Shared hit', formatNumber(row.hit), BLUE],
        ['Shared read', formatNumber(row.read), ORANGE],
        ['Total blocks', formatNumber(row.hit + row.read)],
      ]}
    />
  );
}

function IndexTooltip({ active, payload }: TooltipProps<number, string>) {
  const point = payload?.[0]?.payload as IndexPoint | undefined;
  if (!active || !point) return null;
  return (
    <TooltipBox
      title={point.definition}
      rows={[
        ['Decision', point.selected ? 'Seçildi' : 'Elendi'],
        ['Size', `${point.sizeMb.toFixed(1)} MB`],
        ['Net benefit', formatCompact(point.netBenefit)],
      ]}
    />
  );
}

const legendStyle = { fontSize: 11, color: '#94a3b8' };

function msTick(value: number): string {
  return value >= 1 ? `${formatCompact(value)} ms` : `${String(value)} ms`;
}

interface Props {
  benchmark: BenchmarkReport | null;
  candidates: CandidateScore[];
}

export function BenchmarkCharts({ benchmark, candidates }: Props) {
  const points = indexPoints(candidates);
  if (!benchmark && points.length === 0) return null;

  const selected = points.filter((p) => p.selected);
  const rejected = points.filter((p) => !p.selected);

  return (
    <Panel title="Benchmark Analytics" icon={<BarChart3 className="h-4 w-4 text-cyan-400" />}>
      <div className="grid gap-3 p-3 lg:grid-cols-2" data-testid="benchmark-charts">
        {benchmark ? (
          <>
            <ChartCard title="Execution time per query" subtitle="Median EXPLAIN ANALYZE time on the shadow DB, log scale">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={latencyRows(benchmark)} margin={{ top: 4, right: 8, bottom: 4, left: 8 }} barGap={2} barCategoryGap="24%">
                  <CartesianGrid stroke={GRID} vertical={false} />
                  <XAxis dataKey="queryId" tick={TICK} stroke={AXIS} tickLine={false} interval={0} angle={-12} textAnchor="end" height={44} />
                  <YAxis scale="log" domain={['auto', 'auto']} allowDataOverflow tick={TICK} stroke={AXIS} tickLine={false} tickFormatter={msTick} width={64} />
                  <Tooltip content={<LatencyTooltip />} cursor={{ fill: 'rgba(148, 163, 184, 0.08)' }} />
                  <Legend wrapperStyle={legendStyle} iconType="square" iconSize={9} />
                  <Bar dataKey="before" name="Before" fill={ORANGE} radius={[4, 4, 0, 0]} maxBarSize={28} />
                  <Bar dataKey="after" name="After" fill={BLUE} radius={[4, 4, 0, 0]} maxBarSize={28} />
                </BarChart>
              </ResponsiveContainer>
            </ChartCard>
            <ChartCard title="Buffer blocks touched" subtitle="Shared hit vs shared read, before and after, per query">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={blocksRows(benchmark)} margin={{ top: 4, right: 8, bottom: 4, left: 28 }} barCategoryGap="18%">
                  <CartesianGrid stroke={GRID} vertical={false} />
                  <XAxis dataKey="label" tick={{ ...TICK, fontSize: 10 }} stroke={AXIS} tickLine={false} interval={0} angle={-30} textAnchor="end" height={78} />
                  <YAxis tick={TICK} stroke={AXIS} tickLine={false} tickFormatter={(v: number) => formatCompact(v)} width={56} />
                  <Tooltip content={<BlocksTooltip />} cursor={{ fill: 'rgba(148, 163, 184, 0.08)' }} />
                  <Legend wrapperStyle={legendStyle} iconType="square" iconSize={9} verticalAlign="top" />
                  <Bar dataKey="hit" name="Shared hit" stackId="blocks" fill={BLUE} stroke="#0c1017" strokeWidth={1} maxBarSize={26} />
                  <Bar dataKey="read" name="Shared read" stackId="blocks" fill={ORANGE} stroke="#0c1017" strokeWidth={1} radius={[4, 4, 0, 0]} maxBarSize={26} />
                </BarChart>
              </ResponsiveContainer>
            </ChartCard>
          </>
        ) : (
          <div className="lg:col-span-2">
            <EmptyState icon={<BarChart3 className="h-8 w-8" />} title="No shadow benchmark yet">
              Run a Shadow Benchmark to compare measured execution time and buffer usage before and after the indexes.
            </EmptyState>
          </div>
        )}
        {points.length > 0 && (
          <div className="lg:col-span-2">
            <ChartCard title="Index size vs net cost benefit" subtitle="Every candidate with a positive net benefit; selected ones are the optimal configuration under the budget">
              <ResponsiveContainer width="100%" height="100%">
                <ScatterChart margin={{ top: 8, right: 16, bottom: 8, left: 8 }}>
                  <CartesianGrid stroke={GRID} />
                  <XAxis
                    type="number"
                    dataKey="sizeMb"
                    name="Size"
                    unit=" MB"
                    tick={TICK}
                    stroke={AXIS}
                    tickLine={false}
                    tickFormatter={(v: number) => v.toFixed(0)}
                    label={{ value: 'Estimated size (MB)', position: 'insideBottomRight', offset: -4, fill: '#64748b', fontSize: 11 }}
                  />
                  <YAxis type="number" dataKey="netBenefit" name="Net benefit" tick={TICK} stroke={AXIS} tickLine={false} tickFormatter={(v: number) => formatCompact(v)} width={56} />
                  <ZAxis range={[90, 90]} />
                  <Tooltip content={<IndexTooltip />} cursor={{ stroke: '#334155', strokeDasharray: '3 3' }} />
                  <Legend wrapperStyle={legendStyle} iconType="circle" iconSize={9} verticalAlign="top" />
                  <Scatter name="Elendi (rejected)" data={rejected} fill={NEUTRAL} fillOpacity={0.7} stroke="#0c1017" strokeWidth={2} />
                  <Scatter name="Seçildi (selected)" data={selected} fill={BLUE} stroke="#0c1017" strokeWidth={2} />
                </ScatterChart>
              </ResponsiveContainer>
            </ChartCard>
          </div>
        )}
      </div>
    </Panel>
  );
}
