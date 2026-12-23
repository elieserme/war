import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AuthResponse } from '@/api/types';
import { resetSessionForTests, saveSession } from '@/auth/session';
import { api, ApiError, buildUrl } from './client';
import { saveDocument } from './save-document';

const auth = (n: number) => ({ accessToken: `access-${n}`, refreshToken: `refresh-${n}` }) as unknown as AuthResponse;
const json = (status: number, body: unknown, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } });

beforeEach(() => {
  resetSessionForTests();
  localStorage.clear();
  sessionStorage.clear();
});

describe('client', () => {
  it('refreshes once on token_expired and retries the request', async () => {
    saveSession(auth(1), true);
    const fetch = vi.fn(async (url: string, init: RequestInit) => {
      if (url.endsWith('/auth/refresh')) return json(200, auth(2));
      const authorization = (init.headers as Record<string, string>).Authorization;
      return authorization === 'Bearer access-2'
        ? json(200, { ok: true })
        : json(401, { type: 'https://decisao.net/errors/token_expired', title: 'Não autenticado', status: 401, code: 'token_expired', detail: 'Token de acesso inválido ou expirado.' });
    });
    vi.stubGlobal('fetch', fetch);
    expect(await api.get('/auth/me')).toEqual({ ok: true });
    expect(fetch).toHaveBeenCalledTimes(3);
  });

  it('refreshes first after a reload (no access token in memory)', async () => {
    localStorage.setItem('decisao.refreshToken', 'refresh-1');
    const fetch = vi.fn(async (url: string, _init?: RequestInit) => (url.endsWith('/auth/refresh') ? json(200, auth(2)) : json(200, [])));
    vi.stubGlobal('fetch', fetch);
    await api.get('/stores');
    expect(fetch.mock.calls.map((call) => call[0])).toEqual(['/api/v1/auth/refresh', '/api/v1/stores']);
  });

  it('reads the total of a page from X-Total-Count', async () => {
    saveSession(auth(1), true);
    vi.stubGlobal('fetch', vi.fn(async () => json(200, [{ id: 'a' }], { 'X-Total-Count': '42' })));
    expect(await api.page('/partners', { page: 0, size: 20 })).toEqual({ rows: [{ id: 'a' }], total: 42 });
  });

  it('throws an ApiError on an error status', async () => {
    vi.stubGlobal('fetch', vi.fn(async () =>
      json(422, {
        type: 'https://decisao.net/errors/validation_error',
        title: 'Dados inválidos',
        status: 422,
        code: 'validation_error',
        detail: 'Um ou mais campos são inválidos.',
        errors: { email: ['E-mail inválido.'], 'enderecos[0].rua': ['não deve estar em branco'] },
        requestId: 'req-1',
      })));
    const error = await api.post('/auth/signin', {}, { auth: false }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(422);
    expect((error as ApiError).code).toBe('validation_error');
    expect((error as ApiError).fieldErrors).toEqual({ email: ['E-mail inválido.'], 'enderecos[0].rua': ['não deve estar em branco'] });
    expect((error as ApiError).problem.requestId).toBe('req-1');
  });

  it('builds the query without empty values', () => {
    expect(buildUrl('/partners', { q: 'ana', storeId: null, page: 0, empty: '' })).toBe('/api/v1/partners?q=ana&page=0');
  });
});

describe('saveDocument', () => {
  it('uses the created document on POST and the route ID on an empty PUT', async () => {
    saveSession(auth(1), true);
    const created = { id: 'order-1', code: 'PC-000001' };
    const fetch = vi.fn()
      .mockResolvedValueOnce(json(201, created))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetch);

    expect(await saveDocument('/purchase-orders', undefined, {})).toEqual(created);
    expect(await saveDocument('/purchase-orders', created.id, { notes: 'Edit' })).toMatchObject({ id: created.id });
    expect(fetch.mock.calls.map(([url, options]) => [options.method, url])).toEqual([
      ['POST', '/api/v1/purchase-orders'],
      ['PUT', '/api/v1/purchase-orders/order-1'],
    ]);
  });

  it('propagates a failed edit without retrying or creating a document', async () => {
    saveSession(auth(1), true);
    const fetch = vi.fn(async () => json(422, { status: 422, code: 'validation_error' }));
    vi.stubGlobal('fetch', fetch);

    await expect(saveDocument('/financial-titles', 'title-1', {})).rejects.toMatchObject({ status: 422 });
    expect(fetch).toHaveBeenCalledTimes(1);
  });
});
