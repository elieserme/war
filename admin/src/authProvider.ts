import type { AuthProvider } from "@refinedev/core";
import { API_URL, request } from "./dataProvider";
import {
  type AuthResponse,
  clearSession,
  getAccessToken,
  getRefreshToken,
  problemMessage,
  saveSession,
} from "./session";

interface MeResponse {
  user: { id: string; name: string; email: string; avatarUrl?: string | null };
  company: { id: string; tradeName: string } | null;
  roles: string[];
  permissions: string[];
}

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

  getIdentity: async () => {
    const current = await me();
    return current
      ? {
          id: current.user.id,
          name: current.user.name,
          email: current.user.email,
          avatar: current.user.avatarUrl ?? undefined,
          company: current.company?.tradeName,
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
