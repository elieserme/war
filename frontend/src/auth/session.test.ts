import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AuthResponse } from '@/api/types';
import { clearSession, getAccessToken, getRefreshToken, isRemembered, refreshSession, resetSessionForTests, saveSession } from './session';

const auth = (n: number) => ({ accessToken: `access-${n}`, refreshToken: `refresh-${n}` }) as unknown as AuthResponse;

const ok = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

beforeEach(() => {
  resetSessionForTests();
  localStorage.clear();
  sessionStorage.clear();
});

describe('session storage', () => {
  it('keeps the refresh token in localStorage with remember me, otherwise in sessionStorage', () => {
    saveSession(auth(1), true);
    expect(localStorage.getItem('decisao.refreshToken')).toBe('refresh-1');
    expect(isRemembered()).toBe(true);
    saveSession(auth(2), false);
    expect(localStorage.getItem('decisao.refreshToken')).toBeNull();
    expect(sessionStorage.getItem('decisao.refreshToken')).toBe('refresh-2');
    expect(getAccessToken()).toBe('access-2');
  });

  it('keeps the choice of remember me on the next save', () => {
    saveSession(auth(1), true);
    saveSession(auth(2));
    expect(localStorage.getItem('decisao.refreshToken')).toBe('refresh-2');
  });

  it('clears everything on signout', () => {
    saveSession(auth(1), true);
    clearSession();
    expect(getAccessToken()).toBeNull();
    expect(getRefreshToken()).toBeNull();
  });
});

describe('refreshSession', () => {
  it('makes one call for concurrent callers (the refresh token rotates)', async () => {
    saveSession(auth(1), true);
    const fetch = vi.fn(async (_url: string, _init: RequestInit) => ok(auth(2)));
    vi.stubGlobal('fetch', fetch);
    const results = await Promise.all([
      refreshSession('/api/v1', 'access-1'),
      refreshSession('/api/v1', 'access-1'),
      refreshSession('/api/v1', 'access-1'),
    ]);
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(results.map((result) => result?.accessToken)).toEqual(['access-2', 'access-2', 'access-2']);
    expect(JSON.parse(String(fetch.mock.calls[0][1].body))).toEqual({ refreshToken: 'refresh-1' });
    expect(getRefreshToken()).toBe('refresh-2');
  });

  it('uses the tokens already replaced (by another tab) without a new refresh', async () => {
    saveSession(auth(1), true);
    saveSession(auth(2));
    const fetch = vi.fn();
    vi.stubGlobal('fetch', fetch);
    const result = await refreshSession('/api/v1', 'access-1');
    expect(result?.accessToken).toBe('access-2');
    expect(fetch).not.toHaveBeenCalled();
  });

  it('ends the session when the API refuses the refresh token', async () => {
    saveSession(auth(1), true);
    vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 401 })));
    expect(await refreshSession('/api/v1', 'access-1')).toBeNull();
    expect(getRefreshToken()).toBeNull();
  });

  it('keeps the tokens on a network failure', async () => {
    saveSession(auth(1), true);
    vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError('Failed to fetch'))));
    await expect(refreshSession('/api/v1', 'access-1')).rejects.toThrow('network');
    expect(getRefreshToken()).toBe('refresh-1');
  });

  it('returns null without a refresh token', async () => {
    expect(await refreshSession('/api/v1', null)).toBeNull();
  });
});
