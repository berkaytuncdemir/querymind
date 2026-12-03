import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, QueryMindClient, toApiError } from './client';

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('toApiError', () => {
  it('reads RFC 7807 problem details', async () => {
    const response = new Response(JSON.stringify({ title: 'Validation failed', detail: 'frequency must be positive' }), { status: 400 });
    const error = await toApiError(response);
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(400);
    expect(error.title).toBe('Validation failed');
    expect(error.message).toBe('frequency must be positive');
  });

  it('explains authentication and rate-limit failures', async () => {
    expect((await toApiError(new Response('', { status: 401 }))).message).toMatch(/connect again/);
    const limited = await toApiError(new Response('', { status: 429, headers: { 'Retry-After': '12' } }));
    expect(limited.message).toBe('Rate limit reached, retry in 12s.');
  });

  it('keeps plain-text bodies', async () => {
    expect((await toApiError(new Response('upstream down', { status: 502, statusText: 'Bad Gateway' }))).message).toBe('upstream down');
  });
});

describe('QueryMindClient', () => {
  it('sends the bearer token and JSON body', async () => {
    const fetchMock = vi.fn<(url: string, init: RequestInit) => Promise<Response>>(() =>
      Promise.resolve(new Response(JSON.stringify({ advisor: {}, verification: null, tables: [] }), { status: 200 })),
    );
    vi.stubGlobal('fetch', fetchMock);

    await new QueryMindClient('http://api/', 'jwt-token').liveAdvisor([{ id: 'q', sql: 'SELECT 1', frequency: 1 }], {
      storageBudgetMegabytes: 64,
      writePenaltyWeight: 2,
    });

    const call = fetchMock.mock.calls[0];
    if (!call) throw new Error('fetch was not called');
    const [url, init] = call;
    expect(url).toBe('http://api/api/v1/advisor/live');
    expect(init.method).toBe('POST');
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer jwt-token');
    expect(JSON.parse(init.body as string)).toEqual({
      queries: [{ id: 'q', sql: 'SELECT 1', frequency: 1 }],
      storageBudgetMegabytes: 64,
      writePenaltyWeight: 2,
      verifyWithHypoPg: true,
    });
  });

  it('turns transport failures into a network ApiError', async () => {
    vi.stubGlobal('fetch', () => Promise.reject(new TypeError('Failed to fetch')));
    await expect(new QueryMindClient('', null).databaseStatus()).rejects.toMatchObject({ status: 0, title: 'Network error' });
  });

  it('builds the hub URL from the base URL', () => {
    expect(new QueryMindClient('', null).hubUrl()).toBe('/hubs/progress');
    expect(new QueryMindClient('https://qm.example/', null).hubUrl()).toBe('https://qm.example/hubs/progress');
  });
});
