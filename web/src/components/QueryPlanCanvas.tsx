import {
  Background,
  BackgroundVariant,
  Controls,
  Handle,
  MiniMap,
  Position,
  ReactFlow,
  type Edge,
  type Node,
  type NodeProps,
} from '@xyflow/react';
import { AlertTriangle, ArrowRightLeft, GitBranch, Sparkles, Timer } from 'lucide-react';
import { memo, useMemo, useState } from 'react';
import {
  estimateSeverity,
  nodeLabel,
  operatorFamily,
  parseExplain,
  type OperatorFamily,
  type ParsedPlan,
  type PlanTreeNode,
} from '../lib/explainPlan';
import { formatCompact, formatMs, formatNumber } from '../lib/format';
import { DEFAULT_LAYOUT, layoutPlan } from '../lib/planLayout';
import { Badge, Button, EmptyState, Panel } from './ui';
import { cx } from '../lib/cx';

/** Before/after plans of one workload query, either measured (shadow benchmark) or estimated (HypoPG). */
export interface PlanComparison {
  queryId: string;
  sql: string;
  source: 'benchmark' | 'hypopg';
  beforePlanJson: string | null;
  afterPlanJson: string | null;
  beforeMs: number | null;
  afterMs: number | null;
}

export type PlanMode = 'before' | 'after';

interface PlanNodeData extends Record<string, unknown> {
  plan: PlanTreeNode;
  maxCost: number;
  analyzed: boolean;
}

type PlanFlowNode = Node<PlanNodeData, 'plan'>;

const FAMILY_STYLE: Record<OperatorFamily, { accent: string; label: string }> = {
  'scan-seq': { accent: 'border-l-rose-500', label: 'text-rose-300' },
  'scan-index': { accent: 'border-l-emerald-500', label: 'text-emerald-300' },
  join: { accent: 'border-l-violet-500', label: 'text-violet-300' },
  sort: { accent: 'border-l-amber-500', label: 'text-amber-300' },
  aggregate: { accent: 'border-l-sky-500', label: 'text-sky-300' },
  modify: { accent: 'border-l-fuchsia-500', label: 'text-fuchsia-300' },
  other: { accent: 'border-l-slate-500', label: 'text-slate-300' },
};

const PlanNodeCard = memo(function PlanNodeCard({ data }: NodeProps<PlanFlowNode>) {
  const { plan, maxCost, analyzed } = data;
  const family = operatorFamily(plan.nodeType);
  const style = FAMILY_STYLE[family];
  const severity = estimateSeverity(plan);
  const costShare = maxCost > 0 ? Math.min(1, plan.totalCost / maxCost) : 0;
  const detail = plan.condition ?? plan.filter ?? (plan.sortKeys.length > 0 ? `Sort: ${plan.sortKeys.join(', ')}` : null);

  return (
    <div
      className={cx(
        'w-[280px] rounded-lg border border-l-4 border-surface-600 bg-surface-800/95 text-left shadow-lg shadow-black/40',
        style.accent,
        severity === 'critical' && 'ring-1 ring-rose-500/70',
        severity === 'warning' && 'ring-1 ring-amber-500/60',
      )}
    >
      <Handle type="target" position={Position.Top} className="!h-2 !w-2 !border-0 !bg-slate-500" />
      <div className="space-y-2 px-3 py-2.5">
        <div className="flex items-start justify-between gap-2">
          <div className="min-w-0">
            <div className={cx('truncate text-[13px] font-semibold', style.label)} title={nodeLabel(plan)}>
              {plan.joinType && plan.nodeType.includes('Join') ? `${plan.joinType} ${plan.nodeType}` : plan.nodeType}
            </div>
            {(plan.relation ?? plan.indexName) && (
              <div className="truncate font-mono text-[11px] text-slate-400">
                {plan.indexName ? `${plan.indexName} → ` : ''}
                {plan.relation ?? ''}
              </div>
            )}
          </div>
          {analyzed && plan.exclusiveTimeMs !== null && (
            <span className="flex shrink-0 items-center gap-1 font-mono text-[11px] text-slate-300">
              <Timer className="h-3 w-3 text-slate-500" />
              {formatMs(plan.exclusiveTimeMs)}
            </span>
          )}
        </div>

        <div className="grid grid-cols-2 gap-x-3 gap-y-1 font-mono text-[11px]">
          <span className="text-slate-500">est. rows</span>
          <span className="text-right text-slate-300">{formatNumber(plan.planRows)}</span>
          <span className="text-slate-500">actual rows</span>
          <span className="flex items-center justify-end gap-1 text-slate-300">
            {plan.actualRows === null ? '—' : formatNumber(plan.actualRows)}
            {plan.actualLoops !== null && plan.actualLoops > 1 && <span className="text-slate-500">×{plan.actualLoops}</span>}
          </span>
          <span className="text-slate-500">cost</span>
          <span className="text-right text-slate-300">
            {formatCompact(plan.startupCost)}..{formatCompact(plan.totalCost)}
          </span>
        </div>

        <div className="h-1 overflow-hidden rounded-full bg-surface-700" title={`Share of root cost: ${(costShare * 100).toFixed(0)}%`}>
          <div className="h-full rounded-full bg-cyan-500/70" style={{ width: `${Math.max(2, costShare * 100).toFixed(1)}%` }} />
        </div>

        {(severity !== 'ok' || plan.sortSpilled || plan.rowsRemovedByFilter > 0) && (
          <div className="flex flex-wrap gap-1">
            {severity !== 'ok' && plan.estimateError !== null && (
              <Badge
                tone={severity === 'critical' ? 'rose' : 'amber'}
                title="Planner row estimate deviates from the actual row count"
              >
                <AlertTriangle className="h-3 w-3" />
                {plan.estimateError >= 1000 ? formatCompact(plan.estimateError) : plan.estimateError.toFixed(0)}× misestimate
              </Badge>
            )}
            {plan.sortSpilled && <Badge tone="rose">sort spilled to disk</Badge>}
            {plan.rowsRemovedByFilter > 0 && (
              <Badge tone="amber" title="Rows read and then discarded by a filter">
                −{formatCompact(plan.rowsRemovedByFilter)} filtered
              </Badge>
            )}
          </div>
        )}

        {detail && (
          <div className="truncate font-mono text-[10.5px] text-slate-500" title={detail}>
            {detail}
          </div>
        )}
      </div>
      <Handle type="source" position={Position.Bottom} className="!h-2 !w-2 !border-0 !bg-slate-500" />
    </div>
  );
});

const NODE_TYPES = { plan: PlanNodeCard };

function toFlow(parsed: ParsedPlan): { nodes: PlanFlowNode[]; edges: Edge[] } {
  const positions = layoutPlan(parsed.root, DEFAULT_LAYOUT);
  const maxCost = parsed.root.totalCost;
  const nodes: PlanFlowNode[] = parsed.nodes.map((plan) => ({
    id: plan.id,
    type: 'plan',
    position: positions.get(plan.id) ?? { x: 0, y: 0 },
    data: { plan, maxCost, analyzed: parsed.isAnalyzed },
    draggable: false,
    connectable: false,
  }));

  const edges: Edge[] = parsed.nodes.flatMap((parent) =>
    parent.children.map((child) => {
      const rows = child.actualRows ?? child.planRows;
      return {
        id: `${parent.id}->${child.id}`,
        source: parent.id,
        target: child.id,
        // Child rows flow up into the parent; thicker edges carry more rows.
        style: { stroke: '#475569', strokeWidth: Math.min(6, 1 + Math.log10(Math.max(rows, 1))) },
        label: formatCompact(rows),
        labelStyle: { fill: '#94a3b8', fontSize: 10, fontFamily: 'ui-monospace, monospace' },
        labelBgStyle: { fill: '#0b1220' },
      };
    }),
  );

  return { nodes, edges };
}

function tryParse(json: string | null): { plan: ParsedPlan | null; error: string | null } {
  if (!json) return { plan: null, error: null };
  try {
    return { plan: parseExplain(json), error: null };
  } catch (e) {
    return { plan: null, error: e instanceof Error ? e.message : String(e) };
  }
}

interface Props {
  comparisons: PlanComparison[];
  selectedQueryId: string | null;
  onSelectQuery: (queryId: string) => void;
  onExplain: (comparison: PlanComparison) => void;
}

export function QueryPlanCanvas({ comparisons, selectedQueryId, onSelectQuery, onExplain }: Props) {
  const [mode, setMode] = useState<PlanMode>('before');
  const current = comparisons.find((c) => c.queryId === selectedQueryId) ?? comparisons[0] ?? null;
  const json = current ? (mode === 'before' ? current.beforePlanJson : current.afterPlanJson) : null;
  const { plan, error } = useMemo(() => tryParse(json), [json]);
  const flow = useMemo(() => (plan ? toFlow(plan) : null), [plan]);

  const actions = current && (
    <>
      <select
        aria-label="Query"
        value={current.queryId}
        onChange={(e) => {
          onSelectQuery(e.target.value);
        }}
        className="max-w-[200px] rounded-md border border-surface-600 bg-surface-800 px-2 py-1 font-mono text-xs text-slate-200 focus:border-cyan-500 focus:outline-none"
      >
        {comparisons.map((c) => (
          <option key={c.queryId} value={c.queryId}>
            {c.queryId}
          </option>
        ))}
      </select>
      <div role="tablist" aria-label="Plan version" className="flex rounded-lg border border-surface-600 bg-surface-950 p-0.5 text-xs">
        {(['before', 'after'] as const).map((m) => (
          <button
            key={m}
            type="button"
            role="tab"
            aria-selected={mode === m}
            onClick={() => {
              setMode(m);
            }}
            className={cx(
              'rounded-md px-2.5 py-1 font-medium transition-colors',
              mode === m ? (m === 'before' ? 'bg-rose-500/20 text-rose-200' : 'bg-emerald-500/20 text-emerald-200') : 'text-slate-400 hover:text-slate-200',
            )}
          >
            {m === 'before' ? 'Optimizasyon Öncesi Plan' : 'Optimizasyon Sonrası Plan'}
          </button>
        ))}
      </div>
      <Button
        variant="ghost"
        className="px-2 py-1 text-xs"
        onClick={() => {
          onExplain(current);
        }}
      >
        <Sparkles className="h-3.5 w-3.5 text-violet-300" /> Explain
      </Button>
    </>
  );

  return (
    <Panel title="Query Plan" icon={<GitBranch className="h-4 w-4 text-cyan-400" />} actions={actions} className="h-full">
      {!current ? (
        <EmptyState icon={<GitBranch className="h-8 w-8" />} title="No plan yet">
          Run an analysis or a shadow benchmark to see the EXPLAIN tree of each query before and after the recommended indexes.
        </EmptyState>
      ) : (
        <div className="flex h-full flex-col">
          <div className="flex flex-wrap items-center gap-2 border-b border-surface-700 px-4 py-2 text-[11px] text-slate-400">
            <Badge tone={current.source === 'benchmark' ? 'emerald' : 'violet'}>
              {current.source === 'benchmark' ? 'EXPLAIN ANALYZE · shadow DB' : 'HypoPG estimate'}
            </Badge>
            {current.beforeMs !== null && current.afterMs !== null && (
              <span className="flex items-center gap-1 font-mono">
                {formatMs(current.beforeMs)} <ArrowRightLeft className="h-3 w-3 text-slate-600" /> {formatMs(current.afterMs)}
              </span>
            )}
            {plan && (
              <span className="font-mono">
                {plan.nodes.length} nodes · root cost {formatCompact(plan.root.totalCost)}
                {plan.executionTimeMs !== null && ` · execution ${formatMs(plan.executionTimeMs)}`}
              </span>
            )}
            <span className="ml-auto flex items-center gap-2">
              <Legend color="bg-rose-500" label="Seq Scan" />
              <Legend color="bg-emerald-500" label="Index" />
              <Legend color="bg-violet-500" label="Join" />
              <Legend color="bg-amber-500" label="Sort" />
            </span>
          </div>
          <div className="relative min-h-[420px] flex-1" data-testid="plan-canvas">
            {flow ? (
              <ReactFlow
                key={`${current.queryId}:${mode}`}
                nodes={flow.nodes}
                edges={flow.edges}
                nodeTypes={NODE_TYPES}
                fitView
                fitViewOptions={{ padding: 0.15, maxZoom: 1 }}
                minZoom={0.2}
                nodesDraggable={false}
                nodesConnectable={false}
                proOptions={{ hideAttribution: true }}
                colorMode="dark"
              >
                <Background variant={BackgroundVariant.Dots} gap={18} size={1} color="#1e293b" />
                <Controls showInteractive={false} />
                <MiniMap pannable zoomable nodeColor="#334155" maskColor="rgba(2, 6, 23, 0.7)" />
              </ReactFlow>
            ) : (
              <EmptyState icon={<GitBranch className="h-8 w-8" />} title={error ? 'Plan could not be parsed' : 'Plan not available'}>
                {error ?? 'This query has no plan for the selected version.'}
              </EmptyState>
            )}
          </div>
        </div>
      )}
    </Panel>
  );
}

function Legend({ color, label }: { color: string; label: string }) {
  return (
    <span className="flex items-center gap-1">
      <span className={cx('h-2 w-2 rounded-sm', color)} />
      {label}
    </span>
  );
}
