import { ReactNode } from 'react';
import { Navigate, Outlet, useLocation } from 'react-router';
import { ScreenLoader } from '@/components/screen-loader';
import { useAuth } from './auth-context';
import { safeNext } from './next';

/** The routes of a signed-in user; otherwise the signin, coming back here after it. */
export function RequireAuth() {
  const { status, endedBy } = useAuth();
  const location = useLocation();
  if (status === 'loading') return <ScreenLoader />;
  if (status === 'signedOut') {
    const next = `${location.pathname}${location.search}`;
    const query = new URLSearchParams();
    if (next !== '/') query.set('next', next);
    if (endedBy === 'expired') query.set('expired', '1');
    const search = query.toString();
    return <Navigate to={`/auth/signin${search ? `?${search}` : ''}`} replace />;
  }
  return <Outlet />;
}

/** The pages of the signed-out (signin, signup...): a signed-in user goes to the app. */
export function RequireGuest({ children }: { children: ReactNode }) {
  const location = useLocation();
  const { status } = useAuth();
  if (status === 'loading') return <ScreenLoader />;
  if (status === 'signedIn') return <Navigate to={safeNext(new URLSearchParams(location.search).get('next'))} replace />;
  return <>{children}</>;
}
