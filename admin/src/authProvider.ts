import type { AuthProvider } from "@refinedev/core";
import { API_URL, request } from "./dataProvider";
import { i18n } from "./i18n";
import {
  type AuthResponse,
  type CompanyView,
  type UserView,
  clearSession,
  getAccessToken,
  getRefreshToken,
  hasAdminRole,
  problemMessage,
  saveSession,
  tokenRoles,
} from "./session";

interface MeResponse {
  user: UserView;
  company: CompanyView | null;
  roles: string[];
  permissions: string[];
}

/** What useGetIdentity returns: refine's header reads name and avatar. */
export interface Identity {
  id: string;
  name: string;
  email: string;
  avatar?: string;
  avatarUrl: string | null;
  company?: CompanyView;
  permissions: string[];
}

let permissions: Promise<string[]> | null = null;

/**
 * Forgets the session read from /auth/me: after a signin, a signout or a change of the
 * profile the next read asks the API again.
 */
export function forgetSession() {
  permissions = null;
  meCache = null;
}

/** The permissions of the session, read once (the menu asks for each entry). */
export function currentPermissions(): Promise<string[]> {
  permissions ??= me().then((current) => {
    // A failed read is not kept: the next call tries again
    if (!current) permissions = null;
    return current?.permissions ?? [];
  });
  return permissions;
}

/** Whether the user has the permission; the API sends an owner's as ["*"] (04 §3). */
export const can = (identity: Identity | undefined, permission: string): boolean =>
  identity?.permissions.some((granted) => granted === "*" || granted === permission) ?? false;

export const authProvider: AuthProvider = {
  login: async ({ email, password }) => {
    try {
      const response = await fetch(`${API_URL}/auth/signin`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify({ email, password }),
      });

      const body: unknown = await response.json().catch(() => null);

      if (!response.ok) {
        return {
          success: false,
          error: new Error(problemMessage(body) ?? i18n.t("auth.invalidCredentials")),
        };
      }

      const auth = await adminSession(body as AuthResponse);
      if (!auth) {
        return { success: false, error: new Error(i18n.t("auth.adminOnly")) };
      }
      saveSession(auth);
      forgetSession();
      return { success: true, redirectTo: "/" };
    } catch (error) {
      // fetch fails with a TypeError when the API cannot be reached
      const reachable = error instanceof Error && !(error instanceof TypeError);
      return { success: false, error: reachable ? error : new Error(i18n.t("auth.unreachable")) };
    }
  },

  logout: async () => {
    const accessToken = getAccessToken();
    const refreshToken = getRefreshToken();
    clearSession();
    forgetSession();
    if (accessToken) {
      await signout(accessToken, refreshToken);
    }
    return { success: true, redirectTo: "/login" };
  },

  // Only admins and owners use the panel (05 §2); the roles come from the access token.
  // Without an access token yet, the refresh decides (refreshSession checks the roles too).
  check: async () => {
    const accessToken = getAccessToken();
    if (accessToken && !hasAdminRole(tokenRoles(accessToken))) {
      clearSession();
      return { authenticated: false, redirectTo: "/login", error: new Error(i18n.t("auth.adminOnly")) };
    }
    return accessToken || getRefreshToken()
      ? { authenticated: true }
      : { authenticated: false, redirectTo: "/login" };
  },

  // The data provider already refreshed the tokens on a 401; a 401 here means
  // the session is over. A 403 is a missing permission and keeps the session.
  onError: async (error) => {
    const statusCode =
      (error as { statusCode?: number; status?: number })?.statusCode ??
      (error as { status?: number })?.status;

    if (statusCode === 401) {
      clearSession();
      return { redirectTo: "/login", logout: true, error };
    }

    return {};
  },

  getPermissions: async () => (await me())?.permissions ?? null,

  getIdentity: async (): Promise<Identity | null> => {
    const current = await me();
    return current
      ? {
          id: current.user.id,
          name: current.user.name,
          email: current.user.email,
          // The header shows a small avatar, so the thumbnail is enough
          avatar: current.user.avatarThumbUrl ?? undefined,
          avatarUrl: current.user.avatarUrl,
          company: current.company ?? undefined,
          permissions: current.permissions,
        }
      : null;
  },
};

/**
 * The session to keep after a signin: the one given when the user is an admin of that
 * company, else one in another company of the user where they are (switch-tenant, which
 * ends the first session), else none, and the first session is ended.
 */
async function adminSession(auth: AuthResponse): Promise<AuthResponse | null> {
  if (hasAdminRole(auth.roles)) {
    return auth;
  }
  const other = auth.companies.find((company) => hasAdminRole(company.roles));
  if (!other) {
    await signout(auth.accessToken, auth.refreshToken);
    return null;
  }
  const response = await fetch(`${API_URL}/auth/switch-tenant`, {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      Accept: "application/json",
      Authorization: `Bearer ${auth.accessToken}`,
    },
    body: JSON.stringify({ tenantId: other.tenantId }),
  });
  const body: unknown = await response.json().catch(() => null);
  if (!response.ok) {
    await signout(auth.accessToken, auth.refreshToken);
    throw new Error(problemMessage(body) ?? i18n.t("auth.adminOnly"));
  }
  const switched = body as AuthResponse;
  return hasAdminRole(switched.roles) ? switched : null;
}

// Revokes the refresh token; the access token expires on its own
async function signout(accessToken: string, refreshToken: string | null): Promise<void> {
  await fetch(`${API_URL}/auth/signout`, {
    method: "POST",
    headers: { "Content-Type": "application/json", Authorization: `Bearer ${accessToken}` },
    body: JSON.stringify({ refreshToken }),
  }).catch(() => undefined);
}

// The identity is asked by every useCan of a page as it mounts: one /auth/me a minute
const ME_TTL = 60_000;
let meCache: { at: number; value: Promise<MeResponse | null> } | null = null;

function me(): Promise<MeResponse | null> {
  if (!getAccessToken() && !getRefreshToken()) {
    return Promise.resolve(null);
  }
  if (meCache && Date.now() - meCache.at < ME_TTL) {
    return meCache.value;
  }
  const value = request<MeResponse>("/auth/me").catch(() => {
    // A failed read is not kept: the next call tries again
    meCache = null;
    return null;
  });
  // Through the data provider's helper, so an expired token is refreshed
  meCache = { at: Date.now(), value };
  return value;
}
