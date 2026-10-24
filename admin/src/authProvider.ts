import type { AuthProvider } from "@refinedev/core";
import { API_URL, request } from "./dataProvider";
import {
  type AuthResponse,
  type CompanyView,
  type UserView,
  clearSession,
  getAccessToken,
  getRefreshToken,
  problemMessage,
  saveSession,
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
          error: new Error(problemMessage(body) ?? "Invalid e-mail or password"),
        };
      }

      saveSession(body as AuthResponse);
      return { success: true, redirectTo: "/" };
    } catch {
      return { success: false, error: new Error("Could not reach the API") };
    }
  },

  logout: async () => {
    const accessToken = getAccessToken();
    const refreshToken = getRefreshToken();
    clearSession();
    if (accessToken) {
      // Revokes the refresh token; the access token expires on its own
      await fetch(`${API_URL}/auth/signout`, {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          Authorization: `Bearer ${accessToken}`,
        },
        body: JSON.stringify({ refreshToken }),
      }).catch(() => undefined);
    }
    return { success: true, redirectTo: "/login" };
  },

  check: async () =>
    getAccessToken() || getRefreshToken()
      ? { authenticated: true }
      : { authenticated: false, redirectTo: "/login" },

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

async function me(): Promise<MeResponse | null> {
  if (!getAccessToken() && !getRefreshToken()) {
    return null;
  }
  try {
    // Through the data provider's helper, so an expired token is refreshed
    return await request<MeResponse>("/auth/me");
  } catch {
    return null;
  }
}
