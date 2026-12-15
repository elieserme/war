/**
 * The session of the app (06 §7): who is signed in, in which company, with which roles,
 * permissions and stores; and the calls of /v1/auth. The pages use useAuth().
 */
import { createContext, ReactNode, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, API_URL, setUnauthorizedHandler } from '@/api/client';
import type { AuthResponse, CompanyAccess, CompanyView, InvitationPreview, MeResponse, MfaChallenge, SignInResult, SignUpRequest, UserView } from '@/api/types';
import { clearSession, getRefreshToken, onSession, refreshSession, saveSession } from './session';
import type { SocialToken } from './social';

export type AuthStatus = 'loading' | 'signedIn' | 'signedOut';

/** The waits between the tries of the start while the API does not answer: about 15 s in all */
const START_RETRIES = [1000, 2000, 4000, 8000];

export interface AuthState {
  status: AuthStatus;
  /** Why the last session ended: 'expired' shows "sua sessão expirou" on the signin. */
  endedBy: 'signout' | 'expired' | null;
  user: UserView | null;
  company: CompanyView | null;
  roles: string[];
  permissions: string[];
  /** The stores of the membership; empty = every store. */
  stores: string[];
  companies: CompanyAccess[];
}

export interface AuthContextValue extends AuthState {
  /** Whether the user has the permission (the owner has "*", 04 §3). */
  can: (permission: string | undefined) => boolean;
  /** admin or owner: sees the link to the admin panel (06 §6). */
  isAdmin: boolean;
  /** The challenge of the second factor when the account has it (then verifyMfa), else null. */
  login: (email: string, password: string, remember: boolean) => Promise<MfaChallenge | null>;
  /** Enters with the ID token of Google or Apple (02 §5.7): as login, the challenge of the second factor or null. */
  loginWithSocial: (token: SocialToken, remember: boolean) => Promise<MfaChallenge | null>;
  /** The second step of the signin: the challenge and a code of the app or a recovery code. */
  verifyMfa: (challenge: string, code: string, remember: boolean) => Promise<void>;
  register: (request: SignUpRequest) => Promise<void>;
  logout: (allDevices?: boolean) => Promise<void>;
  switchCompany: (tenantId: string) => Promise<void>;
  previewInvitation: (token: string) => Promise<InvitationPreview>;
  acceptInvitation: (token: string, data: { name?: string; password?: string }) => Promise<MfaChallenge | null>;
  requestPasswordReset: (email: string) => Promise<void>;
  resetPassword: (token: string, newPassword: string) => Promise<void>;
  changePassword: (currentPassword: string, newPassword: string) => Promise<void>;
  updateProfile: (data: { name: string; phone?: string; locale?: string }) => Promise<void>;
  /** Reads /auth/me again (after a change of roles, avatar...). */
  reload: () => Promise<void>;
}

const signedOut: AuthState = {
  status: 'signedOut',
  endedBy: null,
  user: null,
  company: null,
  roles: [],
  permissions: [],
  stores: [],
  companies: [],
};

const AuthContext = createContext<AuthContextValue | null>(null);

function fromAuth(auth: AuthResponse | MeResponse, stores?: string[]): AuthState {
  return {
    status: 'signedIn',
    endedBy: null,
    user: auth.user,
    company: auth.company,
    roles: auth.roles,
    permissions: auth.permissions,
    stores: 'stores' in auth ? auth.stores : (stores ?? []),
    companies: auth.companies,
  };
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<AuthState>({ ...signedOut, status: 'loading' });

  const loadMe = useCallback(async () => {
    const me = await api.get<MeResponse>('/auth/me');
    setState(fromAuth(me));
  }, []);

  // Start: the refresh token of the last visit gives the access token (it lives only in memory)
  useEffect(() => {
    let cancelled = false;
    (async () => {
      if (!getRefreshToken()) {
        if (!cancelled) setState(signedOut);
        return;
      }
      // The API may be away for a moment (a deploy restarts it, the network blinks): the session
      // is still good, so the start waits and tries again before it gives up to the signin
      for (let attempt = 0; !cancelled; attempt++) {
        try {
          const auth = await refreshSession(API_URL, null);
          if (!auth) {
            if (!cancelled) setState({ ...signedOut, endedBy: 'expired' });
            return;
          }
          const me = await api.get<MeResponse>('/auth/me');
          if (!cancelled) setState(fromAuth(me));
          return;
        } catch (error) {
          const refused = error instanceof ApiError && error.status < 500 && error.status !== 408 && error.status !== 429;
          if (refused || attempt >= START_RETRIES.length) {
            // Still no API: nothing to show without it; the signin says it when tried
            if (!cancelled) setState(signedOut);
            return;
          }
          await new Promise((resolve) => setTimeout(resolve, START_RETRIES[attempt]));
        }
      }
    })();
    return () => {
      cancelled = true;
    };
  }, []);

  const queryClient = useQueryClient();
  // The other tabs (and a refresh refused in this one)
  const companyId = useRef<string | null>(null);
  const userId = useRef<string | null>(null);
  companyId.current = state.company?.id ?? null;
  userId.current = state.user?.id ?? null;
  useEffect(
    () =>
      onSession((event) => {
        if (event.type === 'signout') {
          queryClient.clear();
          setState({ ...signedOut, endedBy: event.reason });
          return;
        }
        const switched = companyId.current !== null && companyId.current !== event.auth.company.id;
        const userChanged = userId.current !== null && userId.current !== event.auth.user.id;
        if (switched || userChanged) queryClient.clear();
        setState((current) => fromAuth(event.auth, switched ? [] : current.stores));
        // A switch of company in another tab: the stores of the new membership
        if (switched) void loadMe().catch(() => {});
      }),
    [loadMe, queryClient],
  );

  useEffect(() => {
    setUnauthorizedHandler(() => {
      queryClient.clear();
      setState({ ...signedOut, endedBy: 'expired' });
    });
    return () => setUnauthorizedHandler(null);
  }, [queryClient]);

  // remember undefined: as the current session (a switch of company keeps "remember me")
  const start = useCallback(
    async (auth: AuthResponse, remember?: boolean) => {
      queryClient.clear();
      saveSession(auth, remember);
      setState(fromAuth(auth));
      // The stores of the membership come only from /auth/me
      await loadMe().catch(() => {});
    },
    [loadMe, queryClient],
  );

  const value = useMemo<AuthContextValue>(() => {
    const can = (permission: string | undefined) =>
      !permission || state.permissions.includes('*') || state.permissions.includes(permission);
    return {
      ...state,
      can,
      isAdmin: state.roles.some((role) => role === 'admin' || role === 'owner'),
      async login(email, password, remember) {
        const result = await api.post<SignInResult>('/auth/signin', { email: email.trim(), password }, { auth: false });
        if ('mfaRequired' in result) return result;
        await start(result, remember);
        return null;
      },
      async loginWithSocial(token, remember) {
        const result = await api.post<SignInResult>(
          '/auth/social',
          { provider: token.provider, idToken: token.idToken, nonce: token.nonce },
          { auth: false },
        );
        if ('mfaRequired' in result) return result;
        await start(result, remember);
        return null;
      },
      async verifyMfa(challenge, code, remember) {
        const auth = await api.post<AuthResponse>('/auth/mfa/verify', { challenge, code: code.trim() }, { auth: false });
        await start(auth, remember);
      },
      async register(request) {
        const auth = await api.post<AuthResponse>('/auth/signup', request, { auth: false });
        await start(auth, true);
      },
      async logout(allDevices = false) {
        const refreshToken = getRefreshToken();
        try {
          if (refreshToken) await api.post('/auth/signout', { refreshToken, allDevices });
        } catch {
          // The session ends here anyway: the refresh token is forgotten
        } finally {
          clearSession('signout');
        }
      },
      async switchCompany(tenantId) {
        const auth = await api.post<AuthResponse>('/auth/switch-tenant', { tenantId });
        await start(auth);
      },
      previewInvitation: (token) =>
        api.get<InvitationPreview>(`/auth/invitations/${encodeURIComponent(token)}`, undefined, { auth: false }),
      async acceptInvitation(token, data) {
        // Signed in, the invitation joins the current user; otherwise name and password create it
        const result = await api.post<SignInResult>(`/auth/invitations/${encodeURIComponent(token)}/accept`, data, {
          auth: state.status === 'signedIn',
        });
        // An existing account with the second factor: the code comes next (verifyMfa)
        if ('mfaRequired' in result) return result;
        await start(result, true);
        return null;
      },
      async requestPasswordReset(email) {
        await api.post('/auth/recover-password', { email: email.trim() }, { auth: false });
      },
      async resetPassword(token, newPassword) {
        await api.post('/auth/reset-password', { token, newPassword }, { auth: false });
      },
      async changePassword(currentPassword, newPassword) {
        await api.post('/auth/change-password', { currentPassword, newPassword });
      },
      async updateProfile(data) {
        const me = await api.put<MeResponse>('/auth/me', data);
        setState(fromAuth(me));
      },
      reload: loadMe,
    };
  }, [state, start, loadMe]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth must be used within AuthProvider');
  return context;
}
