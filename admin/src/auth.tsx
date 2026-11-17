import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";

import { type Account, api, clearSession, getAccessToken, saveSession, setSessionEnd, signout, type AuthResponse } from "./api";

interface AuthState {
  /** The signed-in account; undefined while it loads, null when signed out. */
  account: Account | null | undefined;
  signedIn: (auth: AuthResponse) => void;
  signOut: () => Promise<void>;
}

const AuthContext = createContext<AuthState | null>(null);

/** The platform account of the session, read from /auth/me at start. */
export const AuthProvider = ({ children }: { children: ReactNode }) => {
  const [account, setAccount] = useState<Account | null | undefined>(getAccessToken() ? undefined : null);

  useEffect(() => {
    setSessionEnd(() => {
      clearSession();
      setAccount(null);
    });
    if (!getAccessToken()) return;
    api
      .get<Account>("/auth/me")
      .then(setAccount)
      .catch(() => {
        clearSession();
        setAccount(null);
      });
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
