import { afterEach, describe, expect, it, vi } from 'vitest';
import { api, ApiError } from './api';

afterEach(() => vi.unstubAllGlobals());

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('API-Aufrufe', () => {
  it('schickt CSRF-Header und JSON', async () => {
    const fetchMock = vi.fn(async () => json(200, { ok: true }));
    vi.stubGlobal('fetch', fetchMock);
    expect(await api.post('/api/x', { a: 1 })).toEqual({ ok: true });
    const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe('/api/x');
    expect(init.method).toBe('POST');
    expect(init.body).toBe('{"a":1}');
    const headers = init.headers as Record<string, string>;
    expect(headers['X-YLM-CSRF']).toBe('1');
    expect(headers['Content-Type']).toBe('application/json');
  });

  it('macht aus Fehlerantworten einen ApiError mit Code und Meldung', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => json(409, { code: 'conflict', message: 'Schon vorhanden', details: { id: 1 } })));
    const err = await api.get('/api/x').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect(err).toMatchObject({ status: 409, code: 'conflict', message: 'Schon vorhanden', details: { id: 1 } });
  });

  it('liefert bei 204 nichts', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 204 })));
    expect(await api.del('/api/x')).toBeUndefined();
  });
});
