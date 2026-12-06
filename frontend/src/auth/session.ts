/**
 * The tokens of /v1/auth (06 §7):
 * - the access token (JWT, short-lived) only in memory;
 * - the refresh token in localStorage with "remember me", otherwise in sessionStorage (it
 *   ends with the tab).
 *
 * The refresh token rotates on every /auth/refresh, and using a rotated one again ends the
 * whole session (02 §5.4). So one refresh runs at a time across all tabs (Web Locks), and the
 * tab that refreshed hands the new tokens to the others (BroadcastChannel); a signout in one
 * tab signs out all of them.
 */
import type { AuthResponse } from '@/api/types';

const REFRESH_KEY = 'decisao.refreshToken';

export type SessionEvent =
  | { type: 'tokens'; auth: AuthResponse }
  | { type: 'signout'; reason: 'signout' | 'expired' };

type Listener = (event: SessionEvent) => void;

let accessToken: string | null = null;
let lastAuth: AuthResponse | null = null;
const listeners = new Set<Listener>();

const channel: BroadcastChannel | null =
  typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('decisao-auth');

function storages(): Storage[] {
  const found: Storage[] = [];
  for (const name of ['localStorage', 'sessionStorage'] as const) {
    try {
      const storage = globalThis[name];
      if (storage) found.push(storage);
    } catch {
      // Blocked storage (privacy settings): the session lives only in memory
    }
  }
  return found;
}

function read(storage: Storage): string | null {
  try {
    return storage.getItem(REFRESH_KEY);
  } catch {
    return null;
  }
}

/** The storage holding the refresh token of this tab (localStorage wins: "remember me"). */
function holder(): Storage | null {
  return storages().find((storage) => read(storage) !== null) ?? null;
}

export function getAccessToken(): string | null {
  return accessToken;
}

export function getRefreshToken(): string | null {
  const storage = holder();
  return storage ? read(storage) : null;
}

/** Whether the refresh token is kept across browser restarts. */
export function isRemembered(): boolean {
  try {
    return globalThis.localStorage?.getItem(REFRESH_KEY) != null;
  } catch {
    return false;
  }
}

function store(refreshToken: string, remember: boolean) {
  for (const storage of storages()) {
    try {
      storage.removeItem(REFRESH_KEY);
    } catch {
      // ignored
    }
  }
  const target = storages().find((storage) =>
    remember ? storage === globalThis.localStorage : storage === globalThis.sessionStorage,
  );
  try {
    target?.setItem(REFRESH_KEY, refreshToken);
  } catch {
    // Full or blocked: the session lasts while the tab is open
  }
}

function emit(event: SessionEvent) {
  for (const listener of listeners) listener(event);
}

/** Keeps the tokens of a signin, signup, refresh or switch of company. */
export function saveSession(auth: AuthResponse, remember = isRemembered()): void {
  accessToken = auth.accessToken;
  lastAuth = auth;
  store(auth.refreshToken, remember);
  channel?.postMessage({ type: 'tokens', auth } satisfies SessionEvent);
  emit({ type: 'tokens', auth });
}

/** Ends the session of every tab (without calling the API: see signOut in the auth provider). */
export function clearSession(reason: 'signout' | 'expired' = 'signout'): void {
  accessToken = null;
  lastAuth = null;
  for (const storage of storages()) {
    try {
      storage.removeItem(REFRESH_KEY);
    } catch {
      // ignored
    }
  }
  channel?.postMessage({ type: 'signout', reason } satisfies SessionEvent);
  emit({ type: 'signout', reason });
}

export function onSession(listener: Listener): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

channel?.addEventListener('message', (message: MessageEvent<SessionEvent>) => {
  const event = message.data;
  if (event?.type === 'tokens') {
    accessToken = event.auth.accessToken;
    lastAuth = event.auth;
    // A tab with its own session (sessionStorage) follows the rotation too
    if (holder() !== null) store(event.auth.refreshToken, isRemembered());
  } else if (event?.type === 'signout') {
    accessToken = null;
    lastAuth = null;
    // Clear this tab's sessionStorage too (remember=false duplicated tabs).
    try {
      globalThis.sessionStorage?.removeItem(REFRESH_KEY);
    } catch {
      // ignored
    }
  }
  emit(event);
});

/** Runs fn alone across the tabs of this origin (or alone in this tab without Web Locks). */
async function exclusive<T>(fn: () => Promise<T>): Promise<T> {
  const locks = (globalThis.navigator as Navigator | undefined)?.locks;
  if (locks?.request) return locks.request('decisao-refresh', fn);
  return fn();
}

let refreshing: Promise<AuthResponse | null> | null = null;

/**
 * New tokens from the refresh token; null when the session is over. Concurrent callers (401s
 * of parallel requests) share one call. failedToken is the access token the caller saw
 * rejected: when another tab already replaced it, its tokens are used without a new refresh.
 */
export function refreshSession(apiUrl: string, failedToken: string | null = accessToken): Promise<AuthResponse | null> {
  const seenRefresh = getRefreshToken();
  refreshing ??= exclusive(async () => {
    if (accessToken && accessToken !== failedToken && lastAuth) return lastAuth;
    const refreshToken = getRefreshToken();
    if (!refreshToken) return null;
    // Another tab rotated localStorage while we waited on Web Locks, before BroadcastChannel delivered.
    if (seenRefresh && refreshToken !== seenRefresh && lastAuth) return lastAuth;
    let response: Response;
    try {
      response = await fetch(`${apiUrl}/auth/refresh`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
        body: JSON.stringify({ refreshToken }),
      });
    } catch {
      // Network failure: the tokens stay, the next request tries again
      throw new TypeError('network');
    }
    if (!response.ok) {
      if (response.status === 400 || response.status === 401 || response.status === 403) {
        clearSession('expired');
        return null;
      }
      // Transient 5xx/429/408: preserve the refresh token instead of forcing logout.
      throw new TypeError(`refresh_transient_${response.status}`);
    }
    const auth = (await response.json()) as AuthResponse;
    saveSession(auth);
    return auth;
  }).finally(() => {
    refreshing = null;
  });
  return refreshing;
}

/** For the tests: forget the state of the module. */
export function resetSessionForTests(): void {
  accessToken = null;
  lastAuth = null;
  refreshing = null;
  listeners.clear();
}
