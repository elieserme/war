import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";

import {
  type Account,
  api,
  ApiError,
  clearSession,
  getAccessToken,
  hasRefreshToken,
  onSession,
  refreshSession,
  saveSession,
  setSessionEnd,
  signout,
  type AuthResponse,
} from "./api";

interface AuthState {
  /** The signed-in account; undefined while it loads, null when signed out. */
  account: Account | null | undefined;
  signedIn: (auth: AuthResponse) => void;
  signOut: () => Promise<void>;
}

const AuthContext = createContext<AuthState | null>(null);

/** The platform account of the session, bootstrapped via refresh + /auth/me at start. */
export const AuthProvider = ({ children }: { children: ReactNode }) => {
  const [account, setAccount] = useState<Account | null | undefined>(getAccessToken() || hasRefreshToken() ? undefined : null);

  useEffect(() => {
    setSessionEnd(() => {
      setAccount(null);
    });
    const unsubscribe = onSession((event) => {
      if (event.type === "signout") setAccount(null);
      else setAccount(event.account);
    });
    let cancelled = false;
    (async () => {
      if (!getAccessToken()) {
        if (!hasRefreshToken()) return;
        const result = await refreshSession(null);
        if (cancelled) return;
        if (result !== "ok") {
          setAccount(null);
          return;
        }
      }
      try {
        const me = await api.get<Account>("/auth/me");
        if (!cancelled) setAccount(me);
      } catch (err) {
        if (cancelled) return;
        if (err instanceof ApiError && (err.problem.status === 401 || err.problem.status === 403)) {
          clearSession();
        }
        setAccount(null);
      }
    })();
    return () => {
      cancelled = true;
      unsubscribe();
    };
  }, []);

  const signedIn = useCallback((auth: AuthResponse) => {
    saveSession(auth);
    setAccount(auth.account);
  }, []);

  const signOut = useCallback(async () => {
    await signout();
    setAccount(null);
  }, []);

  const value = useMemo(() => ({ account, signedIn, signOut }), [account, signedIn, signOut]);
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
};

export function useAuth(): AuthState {
  const state = useContext(AuthContext);
  if (!state) throw new Error("useAuth outside AuthProvider");
  return state;
}
