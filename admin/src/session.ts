/**
 * Tokens of /v1/auth: a short-lived access token (JWT, sent as Bearer) and an
 * opaque refresh token that rotates on every /auth/refresh. Using a rotated
 * refresh token again ends the whole session, so concurrent 401s share one
 * refresh call.
 */
const ACCESS_KEY = "accessToken";
const REFRESH_KEY = "refreshToken";

export interface AuthResponse {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
  user: UserView;
  company: CompanyView;
  roles: string[];
  permissions: string[];
  companies: { tenantId: string; cnpj: string; tradeName: string; roles: string[] }[];
}

export interface UserView {
  id: string;
  name: string;
  email: string;
  avatarUrl: string | null;
  avatarThumbUrl: string | null;
}

export interface CompanyView {
  id: string;
  cnpj: string;
  legalName: string;
  tradeName: string;
  logoUrl: string | null;
  logoThumbUrl: string | null;
}

/** Body of the API's errors (application/problem+json). Accepts both shapes: the RFC 9457 the huma API writes
 * (`type`, `instance`, `errors` as a list) and the older map-by-field shape. */
export interface Problem {
  type?: string;
  title?: string;
  status?: number;
  /** Code of the problem: the end of `type` (there is no field `code` in the huma API). */
  code?: string;
  detail?: string;
  /** Errors by field of a 422 (the key loses the origin prefix). Normalized in normalizeProblem. */
  errors?: Record<string, string[]>;
  /** The request id (the `instance` of the RFC 9457). */
  instance?: string;
}

/** The origins the API prefixes the location of a field with (02 §8.2). */
const FIELD_ORIGINS = ["body", "query", "path", "header"];

/** The problem as the API writes it (RFC 9457), read before normalization. */
interface RawProblem {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  requestId?: string;
  errors?: Array<{ location?: string; message?: string; value?: string }> | Record<string, string[]>;
}

/**
 * Normalizes the error: `code` is the end of the `type` (there is no field `code`), `errors` is the map the
 * forms read (the key loses the prefix of the origin) and `instance` holds the request id.
 */
export function normalizeProblem(raw: unknown, status = 0): Problem {
  const wire: RawProblem = raw && typeof raw === "object" ? (raw as RawProblem) : {};
  const errors: Record<string, string[]> = {};
  if (Array.isArray(wire.errors)) {
    for (const item of wire.errors) {
      const { location = "", message = "" } = item ?? {};
      const origin = location.slice(0, location.indexOf("."));
      const field = FIELD_ORIGINS.includes(origin) ? location.slice(location.indexOf(".") + 1) : location;
      if (field) (errors[field] ??= []).push(message);
    }
  } else if (wire.errors && typeof wire.errors === "object") {
    for (const [field, messages] of Object.entries(wire.errors)) {
      errors[field] = Array.isArray(messages) ? messages.map(String) : [String(messages)];
    }
  }
  const type = wire.type ?? "";
  return {
    type: type || undefined,
    title: wire.title,
    status: wire.status ?? status,
    code: type ? (type.slice(type.lastIndexOf("/") + 1) || type) : undefined,
    detail: wire.detail,
    errors,
    instance: wire.instance ?? wire.requestId,
  };
}

/** Message of a problem: the first field error, else the detail or title. Accepts both shapes of errors. */
export function problemMessage(body: unknown): string | null {
  if (!body || typeof body !== "object") {
    return null;
  }
  const problem = normalizeProblem(body);
  if (problem.errors) {
    for (const messages of Object.values(problem.errors)) {
      if (messages[0]) return messages[0];
    }
  }
  return problem.detail ?? problem.title ?? null;
}

/** Roles that may use the admin panel (05 §2): owner has every permission. */
const ADMIN_ROLES = ["admin", "owner"];

export const hasAdminRole = (roles: string[] | undefined): boolean =>
  roles?.some((role) => ADMIN_ROLES.includes(role)) ?? false;

/** The roles of the access token (the groups claim); empty when it cannot be read. */
export function tokenRoles(token: string): string[] {
  try {
    const payload = token.split(".")[1].replace(/-/g, "+").replace(/_/g, "/");
    const claims = JSON.parse(atob(payload)) as { groups?: unknown };
    return Array.isArray(claims.groups) ? claims.groups.map(String) : [];
  } catch {
    return [];
  }
}

export const getAccessToken = (): string | null => localStorage.getItem(ACCESS_KEY);

export const getRefreshToken = (): string | null => localStorage.getItem(REFRESH_KEY);

export function saveSession(auth: AuthResponse): void {
  localStorage.setItem(ACCESS_KEY, auth.accessToken);
  localStorage.setItem(REFRESH_KEY, auth.refreshToken);
}

export function clearSession(): void {
  localStorage.removeItem(ACCESS_KEY);
  localStorage.removeItem(REFRESH_KEY);
  // Keys of the previous login
  localStorage.removeItem("token");
  localStorage.removeItem("email");
}

let refreshing: Promise<boolean> | null = null;

/** New tokens from the refresh token; false when the session is over. */
export function refreshSession(apiUrl: string): Promise<boolean> {
  refreshing ??= (async () => {
    const refreshToken = getRefreshToken();
    if (!refreshToken) {
      return false;
    }
    try {
      const response = await fetch(`${apiUrl}/auth/refresh`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify({ refreshToken }),
      });
      if (!response.ok) {
        clearSession();
        return false;
      }
      const auth = (await response.json()) as AuthResponse;
      // The roles may have changed since the login: a member who is no longer an admin leaves
      if (!hasAdminRole(auth.roles)) {
        clearSession();
        return false;
      }
      saveSession(auth);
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
