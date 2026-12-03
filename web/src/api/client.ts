import type {
  BenchmarkReport,
  DatabaseStatus,
  DemoSeedReport,
  SeedStatus,
  IndexShape,
  IssuedToken,
  JobSnapshot,
  LiveAdvisorResponse,
  PlanExplanation,
  StoredReportEnvelope,
  WorkloadQuery,
} from './types';

/** An RFC 7807 problem returned by the API (or a transport failure). */
export class ApiError extends Error {
  readonly status: number;
  readonly title: string;

  constructor(status: number, title: string, detail: string) {
    super(detail);
    this.name = 'ApiError';
    this.status = status;
    this.title = title;
  }
}

interface ProblemDetails {
  title?: string;
  detail?: string;
}

function isProblem(value: unknown): value is ProblemDetails {
  return typeof value === 'object' && value !== null && ('title' in value || 'detail' in value);
}

export async function toApiError(response: Response): Promise<ApiError> {
  const text = await response.text();
  let title = response.statusText || `HTTP ${response.status}`;
  let detail = text;
  try {
    const parsed: unknown = JSON.parse(text);
    if (isProblem(parsed)) {
      title = parsed.title ?? title;
      detail = parsed.detail ?? title;
    }
  } catch {
    detail = text || title;
  }

  if (response.status === 401) {
    detail = 'Session expired or missing — connect again.';
  } else if (response.status === 429) {
    const retry = response.headers.get('Retry-After');
    detail = `Rate limit reached${retry ? `, retry in ${retry}s` : ''}.`;
  }

  return new ApiError(response.status, title, detail);
}

export interface AnalysisSettings {
  storageBudgetMegabytes: number;
  writePenaltyWeight: number;
}

/** Thin typed wrapper over the REST API. */
export class QueryMindClient {
  private readonly baseUrl: string;
  private readonly token: string | null;

  constructor(baseUrl: string, token: string | null) {
    this.baseUrl = baseUrl.replace(/\/+$/, '');
    this.token = token;
  }

  demoSession(): Promise<IssuedToken> {
    return this.request<IssuedToken>('POST', '/api/v1/auth/demo');
  }

  exchangeApiKey(apiKey: string): Promise<IssuedToken> {
    return this.request<IssuedToken>('POST', '/api/v1/auth/token', { apiKey });
  }

  databaseStatus(): Promise<DatabaseStatus[]> {
    return this.request<DatabaseStatus[]>('GET', '/api/v1/database/status');
  }

  seedStatus(): Promise<SeedStatus> {
    return this.request<SeedStatus>('GET', '/api/v1/database/seed');
  }

  /** Loads the demo dataset (binary COPY) as a background job; progress arrives as `seed.progress`. */
  startSeed(scale = 1): Promise<JobSnapshot> {
    return this.request<JobSnapshot>('POST', '/api/v1/database/seed', { scale, replace: true, includeShadow: true });
  }

  seedReport(id: string): Promise<StoredReportEnvelope<DemoSeedReport>> {
    return this.request<StoredReportEnvelope<DemoSeedReport>>('GET', `/api/v1/reports/${encodeURIComponent(id)}`);
  }

  liveAdvisor(queries: WorkloadQuery[], settings: AnalysisSettings): Promise<LiveAdvisorResponse> {
    return this.request<LiveAdvisorResponse>('POST', '/api/v1/advisor/live', { queries, ...settings, verifyWithHypoPg: true });
  }

  startBenchmark(queries: WorkloadQuery[], settings: AnalysisSettings, indexes: IndexShape[], iterations = 5): Promise<JobSnapshot> {
    return this.request<JobSnapshot>('POST', '/api/v1/benchmarks', {
      queries,
      ...settings,
      indexes: indexes.length > 0 ? indexes : null,
      iterations,
      warmupIterations: 1,
    });
  }

  job(id: string): Promise<JobSnapshot> {
    return this.request<JobSnapshot>('GET', `/api/v1/jobs/${encodeURIComponent(id)}`);
  }

  cancelJob(id: string): Promise<JobSnapshot> {
    return this.request<JobSnapshot>('DELETE', `/api/v1/jobs/${encodeURIComponent(id)}`);
  }

  benchmarkReport(id: string): Promise<StoredReportEnvelope<BenchmarkReport>> {
    return this.request<StoredReportEnvelope<BenchmarkReport>>('GET', `/api/v1/reports/${encodeURIComponent(id)}`);
  }

  explain(sql: string, explainJson: string | null): Promise<PlanExplanation> {
    return this.request<PlanExplanation>('POST', '/api/v1/plans/explain', { sql, explainJson });
  }

  hubUrl(): string {
    return `${this.baseUrl}/hubs/progress`;
  }

  private async request<T>(method: string, path: string, body?: unknown): Promise<T> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
    }

    if (this.token) {
      headers.Authorization = `Bearer ${this.token}`;
    }

    let response: Response;
    try {
      response = await fetch(`${this.baseUrl}${path}`, {
        method,
        headers,
        body: body === undefined ? null : JSON.stringify(body),
      });
    } catch (error) {
      const reason = error instanceof Error ? error.message : String(error);
      throw new ApiError(0, 'Network error', `Cannot reach the QueryMind API (${reason}).`);
    }

    if (!response.ok) {
      throw await toApiError(response);
    }

    return (await response.json()) as T;
  }
}
