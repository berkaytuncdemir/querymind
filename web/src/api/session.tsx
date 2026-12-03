import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from 'react';
import { QueryMindClient } from './client';
import type { IssuedToken } from './types';

interface StoredSession {
  baseUrl: string;
  token: string | null;
  expiresAt: string | null;
  mode: 'demo' | 'api-key' | null;
}

export interface Session extends StoredSession {
  client: QueryMindClient;
  isConnected: boolean;
  connectDemo: () => Promise<void>;
  connectWithApiKey: (apiKey: string) => Promise<void>;
  disconnect: () => void;
  setBaseUrl: (url: string) => void;
}

const STORAGE_KEY = 'querymind.session';
const EMPTY: StoredSession = { baseUrl: '', token: null, expiresAt: null, mode: null };

function load(): StoredSession {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return EMPTY;
    const parsed = JSON.parse(raw) as Partial<StoredSession>;
    const expired = parsed.expiresAt ? Date.parse(parsed.expiresAt) <= Date.now() : true;
    return {
      baseUrl: parsed.baseUrl ?? '',
      token: expired ? null : (parsed.token ?? null),
      expiresAt: expired ? null : (parsed.expiresAt ?? null),
      mode: expired ? null : (parsed.mode ?? null),
    };
  } catch {
    return EMPTY;
  }
}

function save(session: StoredSession): void {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(session));
  } catch {
    // Storage can be unavailable (private mode); the session then lives only in memory.
  }
}

const SessionContext = createContext<Session | null>(null);

export function SessionProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<StoredSession>(load);

  const update = useCallback((next: StoredSession) => {
    save(next);
    setState(next);
  }, []);

  const accept = useCallback(
    (token: IssuedToken, mode: StoredSession['mode']) => {
      update({ baseUrl: state.baseUrl, token: token.accessToken, expiresAt: token.expiresAt, mode });
    },
    [state.baseUrl, update],
  );

  const value = useMemo<Session>(() => {
    const anonymous = new QueryMindClient(state.baseUrl, null);
    return {
      ...state,
      client: new QueryMindClient(state.baseUrl, state.token),
      isConnected: state.token !== null,
      connectDemo: async () => {
        accept(await anonymous.demoSession(), 'demo');
      },
      connectWithApiKey: async (apiKey: string) => {
        accept(await anonymous.exchangeApiKey(apiKey), 'api-key');
      },
      disconnect: () => {
        update({ ...EMPTY, baseUrl: state.baseUrl });
      },
      setBaseUrl: (url: string) => {
        update({ ...EMPTY, baseUrl: url.trim() });
      },
    };
  }, [state, accept, update]);

  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

// eslint-disable-next-line react-refresh/only-export-components -- the hook belongs next to its provider
export function useSession(): Session {
  const session = useContext(SessionContext);
  if (!session) {
    throw new Error('useSession must be used inside <SessionProvider>.');
  }

  return session;
}
