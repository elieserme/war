import { lazy, Suspense, type ComponentType } from 'react';
import { Navigate, Route } from 'react-router-dom';
import { PageFallback } from '@/components/erp/page-fallback';
import { BrandedLayout } from './layouts/branded';
import { RequireAuth, RequireGuest } from './require-auth';

function lazyAuth<K extends string, T extends Record<K, ComponentType>>(load: () => Promise<T>, name: K) {
  const Component = lazy<ComponentType>(async () => ({ default: (await load())[name] }));
  return (
    <Suspense fallback={<PageFallback />}>
      <Component />
    </Suspense>
  );
}

/**
 * /auth/* (06 §5). The e-mails of the API link to /auth/change-password?token= (reset) and
 * /auth/accept-invite?token= (invitation), under WEB_URL.
 */
export function authRoutes() {
  return (
    <Route path="auth">
      <Route
        element={
          <RequireGuest>
            <BrandedLayout />
          </RequireGuest>
        }
      >
        <Route path="signin" element={lazyAuth(() => import('./pages/signin-page'), 'SignInPage')} />
        <Route path="reset-password" element={lazyAuth(() => import('./pages/reset-password-pages'), 'ResetPasswordPage')} />
        <Route
          path="reset-password/check-email"
          element={lazyAuth(() => import('./pages/reset-password-pages'), 'ResetPasswordCheckEmailPage')}
        />
      </Route>
      <Route
        element={
          <RequireGuest>
            <BrandedLayout wide />
          </RequireGuest>
        }
      >
        <Route path="signup" element={lazyAuth(() => import('./pages/signup-page'), 'SignUpPage')} />
      </Route>
      {/* Signed in or not: the links of the e-mails (the invitation joins the current user,
          or creates one; the reset of a password works the same signed in) */}
      <Route element={<BrandedLayout />}>
        <Route path="accept-invite" element={lazyAuth(() => import('./pages/invitation-pages'), 'AcceptInvitationPage')} />
        <Route path="change-password" element={lazyAuth(() => import('./pages/reset-password-pages'), 'ChangePasswordPage')} />
        <Route
          path="reset-password/changed"
          element={lazyAuth(() => import('./pages/reset-password-pages'), 'ResetPasswordChangedPage')}
        />
      </Route>
      <Route element={<RequireAuth />}>
        <Route element={<BrandedLayout />}>
          <Route path="select-company" element={lazyAuth(() => import('./pages/invitation-pages'), 'SelectCompanyPage')} />
        </Route>
      </Route>
      <Route index element={<Navigate to="signin" replace />} />
      <Route path="*" element={<Navigate to="signin" replace />} />
    </Route>
  );
}
