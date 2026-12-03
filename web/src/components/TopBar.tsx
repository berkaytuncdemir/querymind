import { Database, KeyRound, LogOut, Plug, Radio, Sparkles } from 'lucide-react';
import { useState } from 'react';
import { useSession } from '../api/session';
import type { HubStatus } from '../hooks/useJobProgress';
import { Badge, Button } from './ui';
import { cx } from '../lib/cx';

const HUB_TONE: Record<HubStatus, 'emerald' | 'amber' | 'neutral'> = {
  connected: 'emerald',
  connecting: 'amber',
  reconnecting: 'amber',
  disconnected: 'neutral',
};

export function TopBar({ hubStatus, databaseLabel }: { hubStatus: HubStatus; databaseLabel: string | null }) {
  const session = useSession();
  const [apiKey, setApiKey] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const run = async (action: () => Promise<void>) => {
    setBusy(true);
    setError(null);
    try {
      await action();
      setApiKey('');
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <header className="sticky top-0 z-30 border-b border-surface-700 bg-surface-950/90 backdrop-blur">
      <div className="flex flex-wrap items-center gap-x-4 gap-y-2 px-5 py-2.5">
        <div className="flex items-center gap-2.5">
          <img src="/favicon.svg" alt="" className="h-7 w-7" />
          <div className="leading-tight">
            <div className="text-[15px] font-semibold tracking-tight text-slate-100">QueryMind</div>
            <div className="text-[11px] text-slate-500">Workload-aware PostgreSQL index advisor</div>
          </div>
        </div>

        <div className="ml-auto flex flex-wrap items-center gap-2">
          {databaseLabel && (
            <Badge tone="sky" title="Target database">
              <Database className="h-3 w-3" />
              {databaseLabel}
            </Badge>
          )}
          <Badge tone={HUB_TONE[hubStatus]} title="SignalR progress channel">
            <Radio className={cx('h-3 w-3', hubStatus === 'connected' && 'animate-pulse')} />
            live {hubStatus}
          </Badge>

          {session.isConnected ? (
            <>
              <Badge tone="emerald" title={session.expiresAt ? `JWT expires ${new Date(session.expiresAt).toLocaleTimeString()}` : undefined}>
                <KeyRound className="h-3 w-3" />
                {session.mode === 'demo' ? 'demo session' : 'API key session'}
              </Badge>
              <Button variant="ghost" onClick={session.disconnect} title="Disconnect">
                <LogOut className="h-4 w-4" />
              </Button>
            </>
          ) : (
            <>
              <Button variant="primary" disabled={busy} onClick={() => void run(session.connectDemo)}>
                <Sparkles className="h-4 w-4" />
                Demo session
              </Button>
              <form
                className="flex items-center gap-1.5"
                onSubmit={(e) => {
                  e.preventDefault();
                  if (apiKey.trim()) void run(() => session.connectWithApiKey(apiKey.trim()));
                }}
              >
                <input
                  type="password"
                  value={apiKey}
                  onChange={(e) => {
                    setApiKey(e.target.value);
                  }}
                  placeholder="API key"
                  aria-label="API key"
                  className="w-44 rounded-lg border border-surface-600 bg-surface-900 px-2.5 py-1.5 text-sm text-slate-200 placeholder:text-slate-600 focus:border-cyan-500/60 focus:outline-none"
                />
                <Button type="submit" disabled={busy || !apiKey.trim()}>
                  <Plug className="h-4 w-4" />
                  Connect
                </Button>
              </form>
            </>
          )}
        </div>
      </div>
      {error && <div className="border-t border-rose-500/30 bg-rose-500/10 px-5 py-1.5 text-xs text-rose-200">{error}</div>}
    </header>
  );
}
