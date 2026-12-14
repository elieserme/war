/**
 * The tokens of /v1/auth (07 §7):
 * - the access token (JWT, short-lived) only in memory;
 * - the refresh token in memory, and in the SecureStore (Keychain / Keystore) with "manter
 *   conectado", so the next opening of the app starts signed in.
 *
 * The refresh token rotates on every /auth/refresh, and using a rotated one again ends the whole
 * session (02 §5.4): so one refresh runs at a time, shared by the requests that got a 401.
 */
import * as SecureStore from 'expo-secure-store';

import {API_URL} from '../config';
import {NetworkError} from '../api/errors';
import {fetchWithTimeout} from '../api/timeout';
import type {AuthResponse} from '../api/types';

const REFRESH_KEY = 'decisao.refreshToken';
const STORE_OPTIONS: SecureStore.SecureStoreOptions = {
  keychainAccessible: SecureStore.AFTER_FIRST_UNLOCK_THIS_DEVICE_ONLY,
};

export type SessionEvent = {type: 'tokens'; auth: AuthResponse} | {type: 'signout'; reason: 'signout' | 'expired'};

type Listener = (event: SessionEvent) => void;

let accessToken: string | null = null;
let refreshToken: string | null = null;
let remembered = false;
let lastAuth: AuthResponse | null = null;
let sessionEpoch = 0;
const listeners = new Set<Listener>();

export function getAccessToken(): string | null {
  return accessToken;
}

export function getRefreshToken(): string | null {
  return refreshToken;
}

/** Whether the refresh token is kept across openings of the app. */
export function isRemembered(): boolean {
  return remembered;
}

/** At the opening of the app: the refresh token of "manter conectado", if any. */
export async function loadStoredSession(): Promise<boolean> {
  try {
    refreshToken = await SecureStore.getItemAsync(REFRESH_KEY);
  } catch {
    // A Keystore that cannot be read (a restored backup): signed out
    refreshToken = null;
  }
  remembered = refreshToken !== null;
  return remembered;
}

async function store(token: string | null) {
  try {
    if (token && remembered) await SecureStore.setItemAsync(REFRESH_KEY, token, STORE_OPTIONS);
    else await SecureStore.deleteItemAsync(REFRESH_KEY);
  } catch {
    // The session lasts while the app is open
  }
}

function emit(event: SessionEvent) {
  for (const listener of listeners) listener(event);
}

/** Keeps the tokens of a signin, refresh or switch of company. remember undefined: as now. */
export async function saveSession(auth: AuthResponse, remember = remembered): Promise<void> {
  sessionEpoch++;
  accessToken = auth.accessToken;
  refreshToken = auth.refreshToken;
  remembered = remember;
  lastAuth = auth;
  await store(auth.refreshToken);
  emit({type: 'tokens', auth});
}

/** Ends the session (without calling the API: see signOut in the auth provider). */
export async function clearSession(reason: 'signout' | 'expired' = 'signout'): Promise<void> {
  sessionEpoch++;
  accessToken = null;
  refreshToken = null;
  lastAuth = null;
  remembered = false;
  await store(null);
  emit({type: 'signout', reason});
}

export function onSession(listener: Listener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

let refreshing: Promise<AuthResponse | null> | null = null;

/**
 * New tokens from the refresh token; null when the session is over. Concurrent callers (the 401s
 * of parallel requests) share one call. failedToken is the access token the caller saw rejected:
 * when a refresh already replaced it, its tokens are used without a new one. Without connection
 * it throws, and the tokens stay for the next try.
 */
export function refreshSession(failedToken: string | null = accessToken): Promise<AuthResponse | null> {
  refreshing ??= (async () => {
    if (accessToken && accessToken !== failedToken && lastAuth) return lastAuth;
    const tokenToUse = refreshToken;
    if (!tokenToUse) return null;
    const epochAtStart = sessionEpoch;
    let response: Response;
    try {
      response = await fetchWithTimeout(`${API_URL}/auth/refresh`, {
        method: 'POST',
        headers: {'Content-Type': 'application/json', Accept: 'application/json'},
        body: JSON.stringify({refreshToken: tokenToUse}),
      });
    } catch {
      throw new NetworkError();
    }
    // If signOut or switchCompany ran while refresh was in flight, do not overwrite the new state.
    if (sessionEpoch !== epochAtStart) return lastAuth;
    if (!response.ok) {
      if (response.status === 400 || response.status === 401 || response.status === 403) {
        await clearSession('expired');
        return null;
      }
      // Transient 5xx/429/408: preserve the refresh token for retry.
      throw new NetworkError();
    }
    const auth = (await response.json()) as AuthResponse;
    if (sessionEpoch !== epochAtStart) return lastAuth;
    await saveSession(auth);
    return auth;
  })().finally(() => {
    refreshing = null;
  });
  return refreshing;
}

/** For the tests: forget the state of the module. */
export function resetSessionForTests(): void {
  sessionEpoch = 0;
  accessToken = null;
  refreshToken = null;
  remembered = false;
  lastAuth = null;
  refreshing = null;
  listeners.clear();
}
