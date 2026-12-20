/**
 * The client of /v1/platform (docs/10 §3.1): a short-lived access token (JWT, sent as Bearer)
 * and an opaque refresh token that rotates on every refresh. Using a rotated refresh token
 * again ends the whole session, so concurrent 401s share one refresh call.
 *
 * `VITE_API_URL` points to the API (e.g. `http://localhost:8080/v1`); in development Vite
 * proxies `/api/*` to it.
 */
export const API_URL = import.meta.env.VITE_API_URL ?? "/api/v1";
const BASE = `${API_URL}/platform`;

const LEGACY_ACCESS_KEY = "platformAccessToken";
export const nextPlatform = import.meta.env.VITE_PLATFORM_NEXT === "true";
const REFRESH_KEY = nextPlatform ? "nextPlatformRefreshToken" : "platformRefreshToken";
const PUBLIC_AUTH_PATHS = new Set(["/auth/signin", "/auth/verify", "/auth/recover", "/auth/refresh", "/auth/signout"]);

export interface Account {
  id: string;
  email: string;
  name: string;
  role: "operator" | "partner";
  status: "active" | "blocked";
  partnerId: string | null;
  mfaEnabled: boolean;
  lastLoginAt: string | null;
  createdAt: string;
}

export interface AuthResponse {
  recoveryCodes?: string[] | null;
  accessToken: string;
  refreshToken: string;
  account: Account;
}

export interface Challenge {
  step: "totp" | "setup" | "recovery";
  challenge: string;
  challengeExpiresAt: string;
  secret?: string;
  otpauthUrl?: string;
}

/** Body of the API's errors (application/problem+json): `code` to decide on, `errors` by field in a 422. */
export interface Problem {
  status: number;
  code?: string;
  detail?: string;
  title?: string;
  errors?: Record<string, string[]>;
}

export class ApiError extends Error {
  constructor(public problem: Problem) {
    super(problemMessage(problem));
  }
}

/** The message of a problem: the first field error, else the detail or the title. */
export function problemMessage(problem: Problem): string {
  for (const messages of Object.values(problem.errors ?? {})) {
    if (messages?.[0]) return messages[0];
  }
  return problem.detail ?? problem.title ?? `Erro ${problem.status}`;
}

// Keep access token in memory only (never persisted in localStorage).
let accessToken: string | null = null;
try {
  localStorage.removeItem(LEGACY_ACCESS_KEY);
} catch {
  // ignored
}

type SessionEvent = { type: "tokens"; accessToken: string; account: Account } | { type: "signout" };
const channel = typeof BroadcastChannel !== "undefined" ? new BroadcastChannel(nextPlatform ? "next-platform-session" : "decisao-platform-session") : null;
const listeners = new Set<(event: SessionEvent) => void>();

export const getAccessToken = (): string | null => accessToken;
export const hasRefreshToken = (): boolean => Boolean(localStorage.getItem(REFRESH_KEY));

export function onSession(listener: (event: SessionEvent) => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

channel?.addEventListener("message", (message: MessageEvent<SessionEvent>) => {
  const event = message.data;
  if (event?.type === "tokens") {
    accessToken = event.accessToken;
  } else if (event?.type === "signout") {
    accessToken = null;
  }
  for (const listener of listeners) listener(event);
});

export function saveSession(auth: AuthResponse): void {
  accessToken = auth.accessToken;
  localStorage.removeItem(LEGACY_ACCESS_KEY);
  localStorage.setItem(REFRESH_KEY, auth.refreshToken);
  const event: SessionEvent = { type: "tokens", accessToken: auth.accessToken, account: auth.account };
  channel?.postMessage(event);
  for (const listener of listeners) listener(event);
}

export function clearSession(): void {
  accessToken = null;
  localStorage.removeItem(LEGACY_ACCESS_KEY);
  localStorage.removeItem(REFRESH_KEY);
  const event: SessionEvent = { type: "signout" };
  channel?.postMessage(event);
  for (const listener of listeners) listener(event);
}

/** Called when the session is over (refresh refused): the app goes to the login. */
let onSessionEnd: () => void = () => undefined;
export const setSessionEnd = (fn: () => void) => {
  onSessionEnd = fn;
};

async function exclusive<T>(fn: () => Promise<T>): Promise<T> {
  const locks = (globalThis.navigator as Navigator | undefined)?.locks;
  if (locks?.request) return locks.request("decisao-platform-refresh", fn);
  return fn();
}

export type RefreshResult = "ok" | "expired" | "transient";
let refreshing: Promise<RefreshResult> | null = null;

export function refreshSession(failedToken: string | null = accessToken): Promise<RefreshResult> {
  const seenRefresh = localStorage.getItem(REFRESH_KEY);
  refreshing ??= exclusive(async (): Promise<RefreshResult> => {
    if (accessToken && accessToken !== failedToken) return "ok";
    const refreshToken = localStorage.getItem(REFRESH_KEY);
    if (!refreshToken) return "expired";
    if (seenRefresh && refreshToken !== seenRefresh && accessToken) return "ok";
    try {
      const response = await fetch(`${BASE}/auth/refresh`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify({ refreshToken }),
      });
      if (!response.ok) {
        if (response.status === 400 || response.status === 401 || response.status === 403) {
          clearSession();
          return "expired";
        }
        return "transient";
      }
      saveSession((await response.json()) as AuthResponse);
      return "ok";
    } catch {
      // Network failure: keep the refresh token so the next request can retry
      return "transient";
    }
  }).finally(() => {
    refreshing = null;
  });
  return refreshing;
}

async function problemOf(response: Response): Promise<Problem> {
  try {
    const body = (await response.json()) as Partial<Problem>;
    return { ...body, status: body.status ?? response.status };
  } catch {
    return { status: response.status };
  }
}

/** A request to /v1/platform; a 401 refreshes the tokens once and tries again. A FormData body goes as
 * multipart/form-data (the files of a support ticket), anything else as JSON. */
export async function request<T>(
  method: string,
  path: string,
  body?: unknown,
  retry = true,
  signal?: AbortSignal,
): Promise<{ data: T; headers: Headers }> {
  const headers: Record<string, string> = { Accept: "application/json" };
  const token = getAccessToken();
  if (token) headers.Authorization = `Bearer ${token}`;
  const form = body instanceof FormData;
  if (body !== undefined && !form) headers["Content-Type"] = "application/json";
  const payload = body === undefined ? undefined : form ? body : JSON.stringify(body);
  const response = await fetch(`${BASE}${path}`, { method, headers, body: payload, signal });
  const basePath = path.split("?")[0];
  if (response.status === 401 && retry && !PUBLIC_AUTH_PATHS.has(basePath) && (token || hasRefreshToken())) {
    const refreshed = await refreshSession(token);
    if (refreshed === "ok") return request<T>(method, path, body, false, signal);
    if (refreshed === "expired") onSessionEnd();
  }
  if (!response.ok) throw new ApiError(await problemOf(response));
  const data = response.status === 204 ? (undefined as T) : ((await response.json()) as T);
  return { data, headers: response.headers };
}

export const api = {
  get: async <T>(path: string, signal?: AbortSignal) => (await request<T>("GET", path, undefined, true, signal)).data,
  post: async <T>(path: string, body: unknown = {}) => (await request<T>("POST", path, body)).data,
  put: async <T>(path: string, body: unknown) => (await request<T>("PUT", path, body)).data,
  /** A page of a list: its items and the total of X-Total-Count. */
  page: async <T>(
    path: string,
    params: Record<string, string | number | boolean | undefined>,
    signal?: AbortSignal,
  ) => {
    const query = new URLSearchParams();
    for (const [key, value] of Object.entries(params)) {
      if (value !== undefined && value !== "" && value !== false) query.set(key, String(value));
    }
    const { data, headers } = await request<T[]>("GET", `${path}?${query}`, undefined, true, signal);
    return { items: data, total: Number(headers.get("X-Total-Count") ?? data.length) };
  },
};

/** Downloads a file of /v1/platform (a report's CSV) with the session; a 401 refreshes once. */
export async function download(path: string, filename: string, retry = true): Promise<void> {
  const token = getAccessToken();
  const response = await fetch(`${BASE}${path}`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (response.status === 401 && retry && (token || hasRefreshToken())) {
    const refreshed = await refreshSession(token);
    if (refreshed === "ok") return download(path, filename, false);
    if (refreshed === "expired") onSessionEnd();
  }
  if (!response.ok) throw new ApiError(await problemOf(response));
  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement("a");
  link.href = url;
  link.download = filename;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export async function signout(): Promise<void> {
  const refreshToken = localStorage.getItem(REFRESH_KEY);
  clearSession();
  if (refreshToken) {
    await fetch(`${BASE}/auth/signout`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ refreshToken }),
    }).catch(() => undefined);
  }
}
