import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr';
import { useCallback, useEffect, useRef, useState } from 'react';
import type { JobSnapshot } from '../api/types';

export type HubStatus = 'disconnected' | 'connecting' | 'connected' | 'reconnecting';

export interface ProgressEvent {
  event: string;
  snapshot: JobSnapshot;
  receivedAt: number;
}

export interface JobProgress {
  hubStatus: HubStatus;
  job: JobSnapshot | null;
  events: ProgressEvent[];
  /** Subscribes to a job's SignalR group; the returned promise resolves with the final snapshot. */
  track: (jobId: string) => Promise<JobSnapshot>;
  reset: () => void;
}

const EVENTS = ['benchmark.progress', 'simulation.progress', 'seed.progress', 'job.completed', 'job.failed'] as const;

/**
 * Live job progress over the SignalR hub (/hubs/progress). The connection is authenticated with the session JWT
 * (sent as access_token, which the server accepts on the hub path) and reconnects automatically.
 */
export function useJobProgress(hubUrl: string, token: string | null): JobProgress {
  // Status is recorded per token so a token change reads as 'connecting' without a synchronous setState in the effect.
  const [hubState, setHubState] = useState<{ token: string | null; status: HubStatus }>({ token: null, status: 'disconnected' });
  const hubStatus: HubStatus = !token ? 'disconnected' : hubState.token === token ? hubState.status : 'connecting';
  const [job, setJob] = useState<JobSnapshot | null>(null);
  const [events, setEvents] = useState<ProgressEvent[]>([]);
  const connectionRef = useRef<HubConnection | null>(null);
  const trackedRef = useRef<string | null>(null);
  const waitersRef = useRef(new Map<string, (snapshot: JobSnapshot) => void>());

  const apply = useCallback((event: string, snapshot: JobSnapshot) => {
    if (snapshot.id !== trackedRef.current) return;
    setJob((current) => (current && current.isFinished && !snapshot.isFinished ? current : snapshot));
    setEvents((list) => [...list, { event, snapshot, receivedAt: Date.now() }]);
    if (snapshot.isFinished) {
      waitersRef.current.get(snapshot.id)?.(snapshot);
      waitersRef.current.delete(snapshot.id);
    }
  }, []);

  useEffect(() => {
    if (!token) {
      return undefined;
    }

    const setHubStatus = (status: HubStatus) => {
      setHubState({ token, status });
    };

    const connection = new HubConnectionBuilder()
      .withUrl(hubUrl, { accessTokenFactory: () => token })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();
    connectionRef.current = connection;
    for (const name of EVENTS) {
      connection.on(name, (snapshot: JobSnapshot) => {
        apply(name, snapshot);
      });
    }

    connection.onreconnecting(() => {
      setHubStatus('reconnecting');
    });
    connection.onreconnected(() => {
      setHubStatus('connected');
      const tracked = trackedRef.current;
      if (tracked) {
        void connection.invoke('Subscribe', tracked);
      }
    });
    connection.onclose(() => {
      setHubStatus('disconnected');
    });

    connection
      .start()
      .then(() => {
        setHubStatus('connected');
      })
      .catch(() => {
        setHubStatus('disconnected');
      });

    return () => {
      connectionRef.current = null;
      void connection.stop();
    };
  }, [hubUrl, token, apply]);

  const track = useCallback(
    async (jobId: string) => {
      const connection = connectionRef.current;
      if (connection?.state !== HubConnectionState.Connected) {
        throw new Error('Live progress channel is not connected.');
      }

      trackedRef.current = jobId;
      setEvents([]);
      const finished = new Promise<JobSnapshot>((resolve) => {
        waitersRef.current.set(jobId, resolve);
      });
      const current = await connection.invoke<JobSnapshot | null>('Subscribe', jobId);
      if (current) {
        apply('subscribe', current);
      }

      return finished;
    },
    [apply],
  );

  const reset = useCallback(() => {
    trackedRef.current = null;
    setJob(null);
    setEvents([]);
  }, []);

  return { hubStatus, job, events, track, reset };
}
