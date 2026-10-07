import type { AuthProvider } from "@refinedev/core";
import { API_URL } from "./dataProvider";

const TOKEN_KEY = "token";
const EMAIL_KEY = "email";

const clearSession = () => {
  localStorage.removeItem(TOKEN_KEY);
  localStorage.removeItem(EMAIL_KEY);
};

interface SignInResponse {
  token?: string;
  expiresIn?: string;
  message?: string;
}

export const authProvider: AuthProvider = {
  login: async ({ email, password }) => {
    try {
      const response = await fetch(`${API_URL}/auth/signin`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify({ email, password }),
      });

      const body: SignInResponse = await response.json().catch(() => ({}));

      if (!response.ok || !body.token) {
        return {
          success: false,
          error: new Error(body.message ?? "Invalid e-mail or password"),
        };
      }

      localStorage.setItem(TOKEN_KEY, body.token);
      localStorage.setItem(EMAIL_KEY, email);

      return { success: true, redirectTo: "/" };
    } catch {
      return { success: false, error: new Error("Could not reach the API") };
    }
  },

  logout: async () => {
    clearSession();
    return { success: true, redirectTo: "/login" };
  },

  check: async () =>
    localStorage.getItem(TOKEN_KEY)
      ? { authenticated: true }
      : { authenticated: false, redirectTo: "/login" },

  onError: async (error) => {
    const statusCode =
      (error as { statusCode?: number; status?: number })?.statusCode ??
      (error as { status?: number })?.status;

    if (statusCode === 401 || statusCode === 403) {
      clearSession();
      return { redirectTo: "/login", logout: true, error };
    }

    return {};
  },

  getPermissions: async () => null,

  getIdentity: async () => {
    const email = localStorage.getItem(EMAIL_KEY);
    return email ? { id: email, name: email } : null;
  },
};
