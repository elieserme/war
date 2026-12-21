import * as SecureStore from 'expo-secure-store';

import {NetworkError} from '../api/errors';
import type {AuthResponse} from '../api/types';
import {
  clearSession,
  getAccessToken,
  getRefreshToken,
  isRemembered,
  loadStoredSession,
  onSession,
  refreshSession,
  resetSessionForTests,
  saveSession,
  type SessionEvent,
} from './session';

jest.mock('expo-secure-store', () => {
  const store = new Map<string, string>();
  return {
    __store: store,
    getItemAsync: jest.fn(async (key: string) => store.get(key) ?? null),
    setItemAsync: jest.fn(async (key: string, value: string) => void store.set(key, value)),
    deleteItemAsync: jest.fn(async (key: string) => void store.delete(key)),
  };
});

const secure = (SecureStore as unknown as {__store: Map<string, string>}).__store;
const KEY = 'decisao.refreshToken';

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

function answer(status: number, body: unknown) {
  return {ok: status >= 200 && status < 300, status, json: async () => body} as Response;
}

const fetchMock = jest.fn();
globalThis.fetch = fetchMock as unknown as typeof fetch;

beforeEach(() => {
  resetSessionForTests();
  secure.clear();
  fetchMock.mockReset();
});

test('"manter conectado" keeps the refresh token in the SecureStore, and the next opening finds it', async () => {
  await saveSession(auth(1), true);
  expect(secure.get(KEY)).toBe('refresh-1');

  resetSessionForTests();
  expect(await loadStoredSession()).toBe(true);
  expect(getRefreshToken()).toBe('refresh-1');
  expect(getAccessToken()).toBeNull();
  expect(isRemembered()).toBe(true);
});

test('without "manter conectado" the token lives only in memory', async () => {
  secure.set(KEY, 'old');
  await saveSession(auth(1), false);
  expect(secure.has(KEY)).toBe(false);
  expect(getRefreshToken()).toBe('refresh-1');
});

test('parallel refreshes share one call, and the rotated token is kept', async () => {
  await saveSession(auth(1), true);
  fetchMock.mockResolvedValueOnce(answer(200, auth(2)));

  const [a, b] = await Promise.all([refreshSession('access-1'), refreshSession('access-1')]);

  expect(fetchMock).toHaveBeenCalledTimes(1);
  expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({refreshToken: 'refresh-1'});
  expect(a?.accessToken).toBe('access-2');
  expect(b?.accessToken).toBe('access-2');
  expect(secure.get(KEY)).toBe('refresh-2');
});

test('a token already replaced by another refresh is not refreshed again', async () => {
  await saveSession(auth(2), true);
  const result = await refreshSession('access-1');
  expect(fetchMock).not.toHaveBeenCalled();
  expect(result?.accessToken).toBe('access-2');
});

test('a refused refresh ends the session as expired', async () => {
  await saveSession(auth(1), true);
  const events: SessionEvent[] = [];
  onSession((event) => events.push(event));
  fetchMock.mockResolvedValueOnce(answer(401, {code: 'token_invalid'}));

  expect(await refreshSession('access-1')).toBeNull();
  expect(getRefreshToken()).toBeNull();
  expect(secure.has(KEY)).toBe(false);
  expect(events).toEqual([{type: 'signout', reason: 'expired'}]);
});

test('without connection the refresh throws and the tokens stay for the next try', async () => {
  await saveSession(auth(1), true);
  fetchMock.mockRejectedValueOnce(new TypeError('Network request failed'));

  await expect(refreshSession('access-1')).rejects.toBeInstanceOf(NetworkError);
  expect(getRefreshToken()).toBe('refresh-1');
  expect(secure.get(KEY)).toBe('refresh-1');
});

test('signing out forgets everything', async () => {
  await saveSession(auth(1), true);
  await clearSession('signout');
  expect(getAccessToken()).toBeNull();
  expect(getRefreshToken()).toBeNull();
  expect(secure.has(KEY)).toBe(false);
});

test('a transient 503 during refresh preserves tokens instead of signing out', async () => {
  await saveSession(auth(1), true);
  fetchMock.mockResolvedValueOnce(answer(503, {code: 'service_unavailable'}));

  await expect(refreshSession('access-1')).rejects.toBeInstanceOf(NetworkError);
  expect(getRefreshToken()).toBe('refresh-1');
  expect(secure.get(KEY)).toBe('refresh-1');
});

test('an in-flight refresh does not resurrect a session cleared by signOut', async () => {
  await saveSession(auth(1), true);
  let resolveFetch!: (res: Response) => void;
  fetchMock.mockReturnValueOnce(new Promise<Response>((r) => (resolveFetch = r)));

  const pending = refreshSession('access-1');
  await clearSession('signout');
  resolveFetch(answer(200, auth(2)));
  await pending;

  expect(getAccessToken()).toBeNull();
  expect(getRefreshToken()).toBeNull();
  expect(secure.has(KEY)).toBe(false);
});
