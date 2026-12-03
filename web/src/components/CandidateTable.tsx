import { CheckCircle2, ListFilter, XCircle } from 'lucide-react';
import { useMemo, useState } from 'react';
import type { CandidateScore } from '../api/types';
import { DECISION_LABEL } from '../lib/decisions';
import { formatCompact } from '../lib/format';
import { Badge, EmptyState, Panel } from './ui';
import { cx } from '../lib/cx';


type SortKey = 'netBenefit' | 'readGain' | 'writePenalty' | 'sizeBytes';
type Filter = 'all' | 'selected' | 'rejected';

const MB = 1024 * 1024;

interface Props {
  candidates: CandidateScore[];
  selectedIndex: string | null;
  onSelect: (candidate: CandidateScore) => void;
}

export function CandidateTable({ candidates, selectedIndex, onSelect }: Props) {
  const [sort, setSort] = useState<SortKey>('netBenefit');
  const [filter, setFilter] = useState<Filter>('all');

  const rows = useMemo(() => {
    const filtered = candidates.filter((c) => (filter === 'all' ? true : filter === 'selected' ? c.selected : !c.selected));
    return [...filtered].sort((a, b) => b[sort] - a[sort] || a.index.localeCompare(b.index));
  }, [candidates, filter, sort]);

  const selectedCount = candidates.filter((c) => c.selected).length;

  const actions = candidates.length > 0 && (
    <div className="flex items-center gap-1.5 text-xs">
      <ListFilter className="h-3.5 w-3.5 text-slate-500" />
      {(['all', 'selected', 'rejected'] as const).map((f) => (
        <button
          key={f}
          type="button"
          onClick={() => {
            setFilter(f);
          }}
          className={cx(
            'rounded-md px-2 py-0.5 transition-colors',
            filter === f ? 'bg-surface-700 text-slate-100' : 'text-slate-400 hover:text-slate-200',
          )}
        >
          {f === 'all' ? `All ${candidates.length}` : f === 'selected' ? `Seçildi ${selectedCount}` : `Elendi ${candidates.length - selectedCount}`}
        </button>
      ))}
    </div>
  );

  return (
    <Panel title="Index Candidates" icon={<CheckCircle2 className="h-4 w-4 text-cyan-400" />} actions={actions}>
      {candidates.length === 0 ? (
        <EmptyState icon={<XCircle className="h-8 w-8" />} title="No candidates yet">
          Candidates are generated from the plan of every workload query and scored by the workload cost model.
        </EmptyState>
      ) : (
        <div className="max-h-[420px] overflow-auto">
          <table className="w-full border-collapse text-left text-xs">
            <thead className="sticky top-0 z-10 bg-surface-900 text-[11px] uppercase tracking-wider text-slate-500">
              <tr>
                <th className="px-4 py-2 font-semibold">Index</th>
                <SortHeader label="Read Gain" column="readGain" sort={sort} onSort={setSort} />
                <SortHeader label="Write Penalty" column="writePenalty" sort={sort} onSort={setSort} />
                <SortHeader label="Net Cost-Benefit" column="netBenefit" sort={sort} onSort={setSort} />
                <SortHeader label="Size MB" column="sizeBytes" sort={sort} onSort={setSort} />
                <th className="px-4 py-2 font-semibold">Decision</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((c) => {
                const decision = DECISION_LABEL[c.decision];
                return (
                  <tr
                    key={c.index}
                    tabIndex={0}
                    onClick={() => {
                      onSelect(c);
                    }}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter' || e.key === ' ') {
                        e.preventDefault();
                        onSelect(c);
                      }
                    }}
                    className={cx(
                      'cursor-pointer border-t border-surface-700/70 transition-colors hover:bg-surface-800/80 focus:bg-surface-800 focus:outline-none',
                      selectedIndex === c.index && 'bg-cyan-500/5',
                    )}
                  >
                    <td className="max-w-[340px] px-4 py-2">
                      <div className="truncate font-mono text-[12px] text-slate-200" title={c.definition}>
                        {c.definition}
                      </div>
                      <div className="truncate text-[11px] text-slate-500">
                        {c.origins} · {c.sourceQueryIds.join(', ')}
                      </div>
                    </td>
                    <td className="px-4 py-2 text-right font-mono text-emerald-300">{formatCompact(c.readGain)}</td>
                    <td className="px-4 py-2 text-right font-mono text-rose-300">{c.writePenalty > 0 ? `−${formatCompact(c.writePenalty)}` : '0'}</td>
                    <td className={cx('px-4 py-2 text-right font-mono font-semibold', c.netBenefit > 0 ? 'text-cyan-300' : 'text-slate-500')}>
                      {formatCompact(c.netBenefit)}
                    </td>
                    <td className="px-4 py-2 text-right font-mono text-slate-300">{(c.sizeBytes / MB).toFixed(1)}</td>
                    <td className="px-4 py-2">
                      <Badge tone={decision.tone} title={c.subsumedBy ? `Subsumed by ${c.subsumedBy}` : decision.reason}>
                        {decision.label}
                      </Badge>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </Panel>
  );
}

function SortHeader({ label, column, sort, onSort }: { label: string; column: SortKey; sort: SortKey; onSort: (key: SortKey) => void }) {
  return (
    <th className="px-4 py-2 text-right font-semibold" aria-sort={sort === column ? 'descending' : 'none'}>
      <button
        type="button"
        onClick={() => {
          onSort(column);
        }}
        className={cx('uppercase tracking-wider transition-colors hover:text-slate-200', sort === column && 'text-cyan-300')}
      >
        {label}
        {sort === column ? ' ↓' : ''}
      </button>
    </th>
  );
}
