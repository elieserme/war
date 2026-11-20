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

const ACCESS_KEY = "platformAccessToken";
const REFRESH_KEY = "platformRefreshToken";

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
  accessToken: string;
  refreshToken: string;
  account: Account;
}

export interface Challenge {
  step: "totp" | "setup";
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

export const getAccessToken = (): string | null => localStorage.getItem(ACCESS_KEY);

export function saveSession(auth: AuthResponse): void {
  localStorage.setItem(ACCESS_KEY, auth.accessToken);
  localStorage.setItem(REFRESH_KEY, auth.refreshToken);
}

export function clearSession(): void {
  localStorage.removeItem(ACCESS_KEY);
  localStorage.removeItem(REFRESH_KEY);
}

/** Called when the session is over (refresh refused): the app goes to the login. */
let onSessionEnd: () => void = () => undefined;
export const setSessionEnd = (fn: () => void) => {
  onSessionEnd = fn;
};

let refreshing: Promise<boolean> | null = null;

function refreshSession(): Promise<boolean> {
  refreshing ??= (async () => {
    const refreshToken = localStorage.getItem(REFRESH_KEY);
    if (!refreshToken) return false;
    try {
      const response = await fetch(`${BASE}/auth/refresh`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify({ refreshToken }),
      });
      if (!response.ok) {
        clearSession();
        return false;
      }
      saveSession((await response.json()) as AuthResponse);
      return true;
    } catch {
      // Network failure: keep the tokens, the next request tries again
      return false;
    }
  })().finally(() => {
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
export async function request<T>(method: string, path: string, body?: unknown, retry = true): Promise<{ data: T; headers: Headers }> {
  const headers: Record<string, string> = { Accept: "application/json" };
  const token = getAccessToken();
  if (token) headers.Authorization = `Bearer ${token}`;
  const form = body instanceof FormData;
  if (body !== undefined && !form) headers["Content-Type"] = "application/json";
  const payload = body === undefined ? undefined : form ? body : JSON.stringify(body);
  const response = await fetch(`${BASE}${path}`, { method, headers, body: payload });
  if (response.status === 401 && retry && token && !path.startsWith("/auth/")) {
    if (await refreshSession()) return request<T>(method, path, body, false);
    onSessionEnd();
  }
  if (!response.ok) throw new ApiError(await problemOf(response));
  const data = response.status === 204 ? (undefined as T) : ((await response.json()) as T);
  return { data, headers: response.headers };
}

export const api = {
  get: async <T>(path: string) => (await request<T>("GET", path)).data,
  post: async <T>(path: string, body: unknown = {}) => (await request<T>("POST", path, body)).data,
  put: async <T>(path: string, body: unknown) => (await request<T>("PUT", path, body)).data,
  /** A page of a list: its items and the total of X-Total-Count. */
  page: async <T>(path: string, params: Record<string, string | number | boolean | undefined>) => {
    const query = new URLSearchParams();
    for (const [key, value] of Object.entries(params)) {
      if (value !== undefined && value !== "" && value !== false) query.set(key, String(value));
    }
    const { data, headers } = await request<T[]>("GET", `${path}?${query}`);
    return { items: data, total: Number(headers.get("X-Total-Count") ?? data.length) };
  },
};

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
