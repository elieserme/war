/**
 * The session of the app (07 §7): who is signed in, in which company, with which roles,
 * permissions and stores; and the calls of /v1/auth. The same rules as the web's auth-context.
 */
import React, {createContext, useCallback, useContext, useEffect, useMemo, useState} from 'react';
import {AppState} from 'react-native';
import AsyncStorage from '@react-native-async-storage/async-storage';
import {useQueryClient} from '@tanstack/react-query';

import {api, setUnauthorizedHandler} from '../api/client';
import type {AuthResponse, CompanyAccess, CompanyView, InvitationPreview, MeResponse, MfaChallenge, SignInResult, UserView} from '../api/types';
import {biometricsAvailable, biometricsEnabled, setBiometricsEnabled} from '../auth/biometrics';
import {RELOCK_AFTER_MS, shouldRelock} from '../auth/relock';
import {clearSession, getRefreshToken, isRemembered, loadStoredSession, onSession, refreshSession, saveSession} from '../auth/session';
import {NetworkError} from '../api/errors';
import type {SocialToken} from '../auth/social';

/** locked: a kept session waits for the biometrics (07 §7) */
export type AuthStatus = 'loading' | 'locked' | 'signedIn' | 'signedOut';

export interface AuthState {
  status: AuthStatus;
  /** Why the last session ended: 'expired' shows "sua sessão terminou" on SignIn. */
  endedBy: 'signout' | 'expired' | null;
  user: UserView | null;
  company: CompanyView | null;
  roles: string[];
  permissions: string[];
  /** The stores of the membership; empty = every store of the company. */
  stores: string[];
  companies: CompanyAccess[];
  /** Right after the signin of a user of several companies: SelectCompany comes first. */
  choosingCompany: boolean;
  /**
   * Signed in without connection (13 §4.4): the kept session and the last /auth/me; the token is
   * renewed when the connection comes back.
   */
  offline: boolean;
}

export interface AuthContextValue extends AuthState {
  /**
   * Signed in, but back from the background after RELOCK_AFTER_MS with the biometrics on: the
   * lock covers the app, which stays as it was (the cart, a form) until the biometrics pass.
   */
  relocked: boolean;
  /** Whether the user has the permission (the owner has "*", 04 §3). */
  can: (permission: string | undefined) => boolean;
  /** The challenge of the second factor when the account has it (then verifyMfa), else null. */
  signIn: (email: string, password: string, remember: boolean) => Promise<MfaChallenge | null>;
  /**
   * The signin with the ID token of Google or Apple (02 §5.7): an account with its e-mail must
   * exist; the challenge of the second factor when the account has it (then verifyMfa), else null.
   */
  signInWithSocial: (token: SocialToken, remember: boolean) => Promise<MfaChallenge | null>;
  /** The second step of the signin: the challenge and a code of the app or a recovery code. */
  verifyMfa: (challenge: string, code: string, remember: boolean) => Promise<void>;
  signOut: (allDevices?: boolean) => Promise<void>;
  /** Another company of the user (POST /auth/switch-tenant); the current one just closes the choice. */
  switchCompany: (tenantId: string) => Promise<void>;
  requestPasswordReset: (email: string) => Promise<void>;
  /** The company and the e-mail of an invitation (public). */
  previewInvitation: (token: string) => Promise<InvitationPreview>;
  /**
   * Accepts an invitation: a name and a password for a new account, the password of an existing
   * one, or nothing when signed in with its e-mail. The session starts kept ("manter conectado");
   * an account with the second factor answers its challenge (then verifyMfa).
   */
  acceptInvitation: (token: string, body: {name?: string; password?: string}) => Promise<MfaChallenge | null>;
  /** Locked: the biometrics passed, the kept session goes on. */
  unlock: () => Promise<void>;
  /** Locked: forget the kept session and sign in with the password. */
  forgetLocked: () => Promise<void>;
  /** Reads /auth/me again. */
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
  choosingCompany: false,
  offline: false,
};

/** The last /auth/me of a kept session, to sign in without connection (13 §4.4) */
const LAST_ME = 'decisao.lastMe';

async function readLastMe(): Promise<MeResponse | null> {
  try {
    const text = await AsyncStorage.getItem(LAST_ME);
    return text ? (JSON.parse(text) as MeResponse) : null;
  } catch {
    return null;
  }
}

const AuthContext = createContext<AuthContextValue | null>(null);

function fromAuth(auth: AuthResponse | MeResponse, current?: AuthState): AuthState {
  return {
    status: 'signedIn',
    endedBy: null,
    user: auth.user,
    company: auth.company,
    roles: auth.roles,
    permissions: auth.permissions,
    // The stores of the membership come only from /auth/me; a refresh keeps them
    stores: 'stores' in auth ? auth.stores : current?.company?.id === auth.company.id ? current.stores : [],
    companies: auth.companies,
    choosingCompany: current?.choosingCompany ?? false,
    offline: false,
  };
}

export function AuthProvider({children}: {children: React.ReactNode}) {
  const [state, setState] = useState<AuthState>({...signedOut, status: 'loading'});
  const [relocked, setRelocked] = useState(false);
  const queryClient = useQueryClient();

  const loadMe = useCallback(async () => {
    const me = await api.get<MeResponse>('/auth/me');
    setState((current) => fromAuth(me, current));
  }, []);

  /** The kept session goes on: the refresh token gives the access token. */
  const resume = useCallback(async (alive: () => boolean = () => true) => {
    try {
      const auth = await refreshSession(null);
      if (!auth) {
        if (alive()) setState({...signedOut, endedBy: 'expired'});
        return;
      }
      const me = await api.get<MeResponse>('/auth/me');
      if (alive()) setState(fromAuth(me));
    } catch (error) {
      // No connection: the kept session goes on offline with the last /auth/me (13 §4.4); without
      // one, SignIn says so when tried and the stored token stays for the next opening
      const last = error instanceof NetworkError ? await readLastMe() : null;
      if (!alive()) return;
      setState(last ? {...fromAuth(last), offline: true} : signedOut);
    }
  }, []);

  // Opening the app: the refresh token of "manter conectado", behind the biometrics when enabled
  useEffect(() => {
    let cancelled = false;
    (async () => {
      if (!(await loadStoredSession())) {
        if (!cancelled) setState(signedOut);
        return;
      }
      if (await biometricsEnabled()) {
        if (await biometricsAvailable()) {
          if (!cancelled) setState({...signedOut, status: 'locked'});
          return;
        }
        // Biometrics were required by the user but are no longer available: fail closed to password login.
        await clearSession('expired');
        if (!cancelled) setState(signedOut);
        return;
      }
      await resume(() => !cancelled);
    })();
    return () => {
      cancelled = true;
    };
  }, [resume]);

  // Back from the background: the lock again, when the biometrics are on and it was away long
  // enough (a quick trip to the camera or the share sheet does not lock)
  const signedIn = state.status === 'signedIn';
  useEffect(() => {
    if (!signedIn) return;
    let away: number | null = null;
    const subscription = AppState.addEventListener('change', (next) => {
      if (next === 'background') away = Date.now();
      else if (next === 'active' && away !== null) {
        const awayMs = Date.now() - away;
        away = null;
        if (awayMs < RELOCK_AFTER_MS) return;
        (async () => {
          const on = (await biometricsEnabled()) && (await biometricsAvailable());
          if (shouldRelock(awayMs, on)) setRelocked(true);
        })().catch(() => undefined);
      }
    });
    return () => subscription.remove();
  }, [signedIn]);

  // A refresh (new tokens) or its refusal (the session is over: the data of the API go too)
  useEffect(
    () =>
      onSession((event) => {
        if (event.type === 'signout') {
          queryClient.clear();
          AsyncStorage.removeItem(LAST_ME).catch(() => undefined);
          // Signing out turns the biometrics of the device off (the next person chooses again)
          if (event.reason === 'signout') setBiometricsEnabled(false).catch(() => undefined);
          setState({...signedOut, endedBy: event.reason});
        }
        else setState((current) => (current.status === 'signedIn' ? fromAuth(event.auth, current) : current));
      }),
    [queryClient],
  );

  // A kept session remembers its /auth/me for the next opening without connection
  useEffect(() => {
    if (state.status !== 'signedIn' || state.offline || !state.user || !state.company || !isRemembered()) return;
    const {user, company, roles, permissions, stores, companies} = state;
    AsyncStorage.setItem(LAST_ME, JSON.stringify({user, company, roles, permissions, stores, companies})).catch(() => undefined);
  }, [state]);

  // Back online after signing in without connection: /auth/me again (roles, stores may have changed)
  const wasOffline = React.useRef(false);
  useEffect(() => {
    if (state.offline) wasOffline.current = true;
    else if (wasOffline.current && state.status === 'signedIn') {
      wasOffline.current = false;
      loadMe().catch(() => undefined);
    }
  }, [state.offline, state.status, loadMe]);

  useEffect(() => {
    setUnauthorizedHandler(() => {
      queryClient.clear();
      setState({...signedOut, endedBy: 'expired'});
    });
    return () => setUnauthorizedHandler(null);
  }, [queryClient]);

  /** A new session: the tokens, then /auth/me for the stores of the membership. */
  const start = useCallback(async (auth: AuthResponse, remember?: boolean, choosingCompany = false) => {
    queryClient.clear();
    setRelocked(false);
    await saveSession(auth, remember);
    setState((current) => ({...fromAuth(auth, current), choosingCompany}));
    try {
      const me = await api.get<MeResponse>('/auth/me');
      setState((current) => fromAuth(me, current));
    } catch {
      // The roles and permissions of the signin are enough to go on
    }
  }, [queryClient]);

  const value = useMemo<AuthContextValue>(() => {
    const can = (permission: string | undefined) =>
      !permission || state.permissions.includes('*') || state.permissions.includes(permission);
    return {
      ...state,
      // Only over a session: one that ended while locked does not lock the next
      relocked: relocked && state.status === 'signedIn',
      can,
      async signIn(email, password, remember) {
        const result = await api.post<SignInResult>('/auth/signin', {email: email.trim(), password}, {auth: false});
        if ('mfaRequired' in result) return result;
        await start(result, remember, result.companies.length > 1);
        return null;
      },
      async signInWithSocial(token, remember) {
        const result = await api.post<SignInResult>('/auth/social', token, {auth: false});
        if ('mfaRequired' in result) return result;
        await start(result, remember, result.companies.length > 1);
        return null;
      },
      async verifyMfa(challenge, code, remember) {
        const auth = await api.post<AuthResponse>('/auth/mfa/verify', {challenge, code: code.trim()}, {auth: false});
        await start(auth, remember, auth.companies.length > 1);
      },
      async signOut(allDevices = false) {
        const refreshToken = getRefreshToken();
        try {
          if (refreshToken) await api.post('/auth/signout', {refreshToken, allDevices});
        } catch {
          // The session ends here anyway: the refresh token is forgotten
        } finally {
          await clearSession('signout');
        }
      },
      async switchCompany(tenantId) {
        if (tenantId === state.company?.id) {
          setState((current) => ({...current, choosingCompany: false}));
          return;
        }
        const auth = await api.post<AuthResponse>('/auth/switch-tenant', {tenantId});
        await start(auth);
      },
      async requestPasswordReset(email) {
        await api.post('/auth/recover-password', {email: email.trim()}, {auth: false});
      },
      async previewInvitation(token) {
        return api.get<InvitationPreview>(`/auth/invitations/${encodeURIComponent(token)}`, undefined, {auth: false});
      },
      async acceptInvitation(token, body) {
        // Signed in, the session proves the e-mail; otherwise the password does
        const signedIn = state.status === 'signedIn' && !body.password;
        const result = await api.post<SignInResult>(`/auth/invitations/${encodeURIComponent(token)}/accept`, body, {auth: signedIn});
        if ('mfaRequired' in result) return result;
        await start(result, true);
        return null;
      },
      async unlock() {
        // Locked again on the way back: the session in memory goes on as it was
        if (relocked && state.status === 'signedIn') {
          setRelocked(false);
          return;
        }
        // The lock screen shows its own wait (the splash is gone)
        await resume();
      },
      async forgetLocked() {
        setRelocked(false);
        await clearSession('expired');
        setState(signedOut);
      },
      reload: loadMe,
    };
  }, [state, relocked, start, loadMe, resume]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth must be used within AuthProvider');
  return context;
}
