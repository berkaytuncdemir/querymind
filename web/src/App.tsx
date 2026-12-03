import { useCallback, useEffect, useMemo, useState } from 'react';
import { ApiError } from './api/client';
import { useSession } from './api/session';
import type { BenchmarkReport, CandidateScore, DatabaseStatus, LiveAdvisorResponse, WorkloadQuery } from './api/types';
import { BenchmarkCharts } from './components/BenchmarkCharts';
import { CandidateTable } from './components/CandidateTable';
import { ExplainDrawer, type DrawerTarget } from './components/ExplainDrawer';
import { JobProgressPanel } from './components/JobProgressPanel';
import { QueryPlanCanvas, type PlanComparison } from './components/QueryPlanCanvas';
import { SummaryStrip } from './components/SummaryStrip';
import { TopBar } from './components/TopBar';
import { ErrorNote } from './components/ui';
import { WorkloadStudio, type StudioSettings } from './components/WorkloadStudio';
import { TEMPLATES, type WorkloadTemplate } from './data/templates';
import { useJobProgress } from './hooks/useJobProgress';
import { buildComparisons } from './lib/comparisons';

const INITIAL = TEMPLATES[0];

function message(error: unknown): string {
  if (error instanceof ApiError) return error.title && error.title !== error.message ? `${error.title}: ${error.message}` : error.message;
  return error instanceof Error ? error.message : String(error);
}

export function App() {
  const session = useSession();
  const { client, token, isConnected } = session;
  const progress = useJobProgress(client.hubUrl(), token);

  const [queries, setQueries] = useState<WorkloadQuery[]>(INITIAL?.queries ?? []);
  const [activeTemplate, setActiveTemplate] = useState<string | null>(INITIAL?.id ?? null);
  const [settings, setSettings] = useState<StudioSettings>({
    storageBudgetMegabytes: INITIAL?.storageBudgetMegabytes ?? 256,
    writePenaltyWeight: INITIAL?.writePenaltyWeight ?? 1,
  });
  const [analysis, setAnalysis] = useState<LiveAdvisorResponse | null>(null);
  const [benchmark, setBenchmark] = useState<BenchmarkReport | null>(null);
  const [analyzing, setAnalyzing] = useState(false);
  const [benchmarking, setBenchmarking] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [selectedQueryId, setSelectedQueryId] = useState<string | null>(null);
  const [selectedIndex, setSelectedIndex] = useState<string | null>(null);
  const [drawer, setDrawer] = useState<DrawerTarget | null>(null);
  const [databases, setDatabases] = useState<DatabaseStatus[]>([]);
  const [datasetSeeded, setDatasetSeeded] = useState<boolean | null>(null);
  const [seeding, setSeeding] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    if (!isConnected) return undefined;
    let active = true;
    client
      .databaseStatus()
      .then((status) => {
        if (active) setDatabases(status);
      })
      .catch(() => {
        if (active) setDatabases([]);
      });
    client
      .seedStatus()
      .then((status) => {
        if (active) setDatasetSeeded(status.seeded);
      })
      .catch(() => {
        if (active) setDatasetSeeded(null);
      });
    return () => {
      active = false;
    };
  }, [client, isConnected]);

  const comparisons = useMemo(() => buildComparisons(queries, analysis, benchmark), [queries, analysis, benchmark]);
  const candidates = benchmark?.advisor?.candidates ?? analysis?.advisor.candidates ?? [];
  const whatIf = benchmark?.whatIf ?? analysis?.verification ?? null;

  const applyTemplate = (template: WorkloadTemplate) => {
    setQueries(template.queries);
    setActiveTemplate(template.id);
    setSettings({ storageBudgetMegabytes: template.storageBudgetMegabytes, writePenaltyWeight: template.writePenaltyWeight });
  };

  const changeQueries = (next: WorkloadQuery[]) => {
    setQueries(next);
    setActiveTemplate(null);
  };

  const analyze = async () => {
    setAnalyzing(true);
    setError(null);
    try {
      const result = await client.liveAdvisor(queries, settings);
      setAnalysis(result);
      setBenchmark(null);
      progress.reset();
      setSelectedQueryId(result.verification?.queries[0]?.queryId ?? null);
    } catch (e) {
      setError(message(e));
    } finally {
      setAnalyzing(false);
    }
  };

  const runBenchmark = async () => {
    setBenchmarking(true);
    setError(null);
    try {
      // No explicit indexes: the job runs the full advisor → HypoPG → shadow pipeline and streams every phase.
      const job = await client.startBenchmark(queries, settings, []);
      const final = await progress.track(job.id);
      if (final.state !== 'Succeeded' || !final.reportId) {
        throw new Error(final.error ?? `Benchmark ${final.state.toLowerCase()}.`);
      }

      const stored = await client.benchmarkReport(final.reportId);
      setBenchmark(stored.report);
      setSelectedQueryId(stored.report.queries.find((q) => !q.isWrite)?.queryId ?? stored.report.queries[0]?.queryId ?? null);
    } catch (e) {
      setError(message(e));
    } finally {
      setBenchmarking(false);
    }
  };

  const seedDataset = async () => {
    setSeeding(true);
    setError(null);
    setNotice(null);
    try {
      const job = await client.startSeed(1);
      const final = await progress.track(job.id);
      if (final.state !== 'Succeeded' || !final.reportId) {
        throw new Error(final.error ?? `Seeding ${final.state.toLowerCase()}.`);
      }

      const { report } = await client.seedReport(final.reportId);
      setDatasetSeeded(true);
      setAnalysis(null);
      setBenchmark(null);
      setNotice(
        `Demo dataset loaded: ${report.totalRows.toLocaleString('en-US')} rows into ${String(report.databases.length)} database(s) in ${(report.durationMs / 1000).toFixed(1)} s (${Math.round(report.rowsPerSecond).toLocaleString('en-US')} rows/s, binary COPY).`,
      );
    } catch (e) {
      setError(message(e));
    } finally {
      setSeeding(false);
    }
  };

  const cancel = () => {
    const job = progress.job;
    if (!job) return;
    client.cancelJob(job.id).catch((e: unknown) => {
      setError(message(e));
    });
  };

  const explainQuery = async (comparison: PlanComparison) => {
    setDrawer({ kind: 'query', comparison, loading: true, explanation: null, error: null });
    try {
      const explanation = await client.explain(comparison.sql, comparison.beforePlanJson);
      setDrawer((d) => (d?.kind === 'query' && d.comparison.queryId === comparison.queryId ? { ...d, loading: false, explanation } : d));
    } catch (e) {
      const text = message(e);
      setDrawer((d) => (d?.kind === 'query' && d.comparison.queryId === comparison.queryId ? { ...d, loading: false, error: text } : d));
    }
  };

  const showCandidate = (candidate: CandidateScore) => {
    setSelectedIndex(candidate.index);
    const hypoPg = whatIf?.indexes.find((i) => i.createIndexSql === candidate.createIndexSql || i.definition === candidate.definition) ?? null;
    setDrawer({ kind: 'index', candidate, hypoPg });
  };

  const closeDrawer = useCallback(() => {
    setDrawer(null);
  }, []);

  const target = databases.find((d) => d.role === 'Target');
  const databaseLabel = target?.reachable ? `${target.database ?? 'target'} · PG ${target.serverVersion ?? '?'}${target.hypoPgVersion ? ` · HypoPG ${target.hypoPgVersion}` : ''}` : null;

  return (
    <div className="flex min-h-screen flex-col">
      <TopBar hubStatus={progress.hubStatus} databaseLabel={databaseLabel} />
      <main className="grid flex-1 gap-4 p-4 xl:grid-cols-[400px_minmax(0,1fr)]">
        <div className="xl:sticky xl:top-[68px] xl:h-[calc(100vh-84px)]">
          <WorkloadStudio
            queries={queries}
            settings={settings}
            activeTemplate={activeTemplate}
            disabled={!isConnected}
            analyzing={analyzing}
            benchmarking={benchmarking}
            seeding={seeding}
            datasetSeeded={datasetSeeded}
            onSeed={() => void seedDataset()}
            onQueriesChange={changeQueries}
            onSettingsChange={setSettings}
            onTemplate={applyTemplate}
            onAnalyze={() => void analyze()}
            onBenchmark={() => void runBenchmark()}
          />
        </div>
        <div className="flex min-w-0 flex-col gap-4">
          {!isConnected && (
            <div className="rounded-xl border border-cyan-500/30 bg-cyan-500/5 px-4 py-3 text-sm text-cyan-100">
              Start a <strong>demo session</strong> or exchange an API key in the top bar to run analyses against the target database.
            </div>
          )}
          {error && <ErrorNote message={error} />}
          {notice && (
            <div role="status" className="rounded-lg border border-emerald-500/40 bg-emerald-500/10 px-3 py-2 text-xs text-emerald-200">
              {notice}
            </div>
          )}
          <JobProgressPanel job={progress.job} events={progress.events} onCancel={cancel} />
          <SummaryStrip analysis={analysis} benchmark={benchmark} />
          <div className="h-[560px]">
            <QueryPlanCanvas
              comparisons={comparisons}
              selectedQueryId={selectedQueryId}
              onSelectQuery={setSelectedQueryId}
              onExplain={(c) => void explainQuery(c)}
            />
          </div>
          <CandidateTable candidates={candidates} selectedIndex={selectedIndex} onSelect={showCandidate} />
          <BenchmarkCharts benchmark={benchmark} candidates={candidates} />
        </div>
      </main>
      <ExplainDrawer target={drawer} onClose={closeDrawer} />
    </div>
  );
}
