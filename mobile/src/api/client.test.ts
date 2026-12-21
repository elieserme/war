import type {AuthResponse} from './types';
import {API_URL} from '../config';
import {resetSessionForTests, saveSession} from '../auth/session';
import {ApiError, api, buildUrl, errorMessage, NetworkError, normalizeProblem, setUnauthorizedHandler} from './client';

jest.mock('expo-secure-store', () => ({
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

function auth(n: number): AuthResponse {
  return {
    accessToken: `access-${n}`,
    accessTokenExpiresAt: '2026-11-20T12:15:00Z',
    refreshToken: `refresh-${n}`,
    refreshTokenExpiresAt: '2026-12-20T12:00:00Z',
    stores: ['s1'],
    companies: [],
    company: {id: 'c1', cnpj: '', legalName: 'L', tradeName: 'T', logoUrl: null, logoThumbUrl: null},
    permissions: [],
    roles: [],
    user: {id: 'u1', name: 'Ana', email: 'ana@x.com.br', locale: 'pt-BR', mfaEnabled: false, phone: null, avatarUrl: null, avatarThumbUrl: null},
  };
}

function answer(status: number, body?: unknown, headers: Record<string, string> = {}): Response {
  const text = body === undefined ? '' : JSON.stringify(body);
  const response = {
    ok: status >= 200 && status < 300,
    status,
    headers: {get: (name: string) => headers[name] ?? null},
    text: async () => text,
    json: async () => body,
    clone: () => response,
  };
  return response as unknown as Response;
}

const fetchMock = jest.fn();
globalThis.fetch = fetchMock as unknown as typeof fetch;

beforeEach(() => {
  resetSessionForTests();
  fetchMock.mockReset();
  setUnauthorizedHandler(null);
});

const authorization = (call: number) => fetchMock.mock.calls[call][1].headers.Authorization;

test('builds the query, repeating the arrays and leaving out the empty values', () => {
  expect(buildUrl('/products', {q: 'café', page: 0, empty: '', none: null, id: ['a', 'b']})).toBe(
    `${API_URL}/products?q=caf%C3%A9&page=0&id=a&id=b`,
  );
});

test('an expired access token is refreshed once and the request runs again', async () => {
  await saveSession(auth(1), false);
  fetchMock
    .mockResolvedValueOnce(answer(401, {status: 401, code: 'token_expired'}))
    .mockResolvedValueOnce(answer(200, auth(2)))
    .mockResolvedValueOnce(answer(200, {ok: true}));

  await expect(api.get('/auth/me')).resolves.toEqual({ok: true});
  expect(authorization(0)).toBe('Bearer access-1');
  expect(fetchMock.mock.calls[1][0]).toBe(`${API_URL}/auth/refresh`);
  expect(authorization(2)).toBe('Bearer access-2');
});

test('a refused refresh calls the unauthorized handler', async () => {
  await saveSession(auth(1), false);
  const handler = jest.fn();
  setUnauthorizedHandler(handler);
  fetchMock
    .mockResolvedValueOnce(answer(401, {status: 401, code: 'token_expired'}))
    .mockResolvedValueOnce(answer(401, {status: 401, code: 'token_invalid'}));

  await expect(api.get('/auth/me')).rejects.toBeInstanceOf(ApiError);
  expect(handler).toHaveBeenCalledTimes(1);
});

test('the public routes go without a token', async () => {
  fetchMock.mockResolvedValueOnce(answer(204));
  await api.post('/auth/recover-password', {email: 'a@b.com.br'}, {auth: false});
  expect(authorization(0)).toBeUndefined();
});

test('a 422 shows the first message of a field; a 409 without a body, the message of its status', async () => {
  fetchMock.mockResolvedValueOnce(answer(422, {status: 422, title: 'Inválido', errors: {email: ['E-mail inválido.']}}));
  await expect(api.post('/x', {}, {auth: false})).rejects.toThrow('E-mail inválido.');

  fetchMock.mockResolvedValueOnce(answer(409));
  await expect(api.post('/x', {}, {auth: false})).rejects.toThrow(/Já existe um registro/);
});

test('without connection the error says so', async () => {
  fetchMock.mockRejectedValueOnce(new TypeError('Network request failed'));
  const error = await api.get('/x', undefined, {auth: false}).catch((e) => e);
  expect(error).toBeInstanceOf(NetworkError);
  expect(errorMessage(error)).toMatch(/Sem conexão/);
});

/** A request that never answers: it only settles when its signal is aborted */
function stalled(_url: string, init: RequestInit): Promise<Response> {
  return new Promise((_, reject) => {
    init.signal?.addEventListener('abort', () => reject(Object.assign(new Error('Aborted'), {name: 'AbortError'})));
  });
}

test('a request that never answers ends as no connection, past the time limit', async () => {
  jest.useFakeTimers();
  try {
    fetchMock.mockImplementationOnce(stalled);
    const pending = api.get('/x', undefined, {auth: false}).catch((e) => e);
    await jest.advanceTimersByTimeAsync(30_000);
    expect(await pending).toBeInstanceOf(NetworkError);
  } finally {
    jest.useRealTimers();
  }
});

test('an abort of the caller stays an abort, not a lost connection', async () => {
  fetchMock.mockImplementationOnce(stalled);
  const controller = new AbortController();
  const pending = api.get('/x', undefined, {auth: false, signal: controller.signal}).catch((e: Error) => e);
  controller.abort();
  expect(((await pending) as Error).name).toBe('AbortError');
});

test('a page reads the total of X-Total-Count', async () => {
  await saveSession(auth(1), false);
  fetchMock.mockResolvedValueOnce(answer(200, [{id: 's1'}], {'X-Total-Count': '7'}));
  await expect(api.page('/stores', {page: 0, size: 1})).resolves.toEqual({rows: [{id: 's1'}], total: 7});
});

test('normalizes the errors of a problem into lists', () => {
  expect(normalizeProblem({errors: {name: 'Obrigatório.'}}, 422)).toEqual({status: 422, errors: {name: ['Obrigatório.']}});
});
