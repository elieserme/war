import { Suspense, type ComponentType } from 'react';
import { Navigate, Route } from 'react-router-dom';
import { PageFallback } from '@/components/erp/page-fallback';
import { lazyPage } from '@/lib/lazy-page';
import { BrandedLayout } from './layouts/branded';
import { RequireAuth, RequireGuest } from './require-auth';

// Created once, at the load of the module. A lazy() made during a render is a new component on
// every render: a navigation (a transition) then suspends again on each retry, and React keeps
// the old page on screen, so the links of these pages did nothing.
const SignInPage = lazyPage(() => import('./pages/signin-page').then((m) => m.SignInPage));
const SignUpPage = lazyPage(() => import('./pages/signup-page').then((m) => m.SignUpPage));
const ResetPasswordPage = lazyPage(() => import('./pages/reset-password-pages').then((m) => m.ResetPasswordPage));
const ResetPasswordCheckEmailPage = lazyPage(() =>
  import('./pages/reset-password-pages').then((m) => m.ResetPasswordCheckEmailPage),
);
const ResetPasswordChangedPage = lazyPage(() =>
  import('./pages/reset-password-pages').then((m) => m.ResetPasswordChangedPage),
);
const ChangePasswordPage = lazyPage(() => import('./pages/reset-password-pages').then((m) => m.ChangePasswordPage));
const AcceptInvitationPage = lazyPage(() => import('./pages/invitation-pages').then((m) => m.AcceptInvitationPage));
const SelectCompanyPage = lazyPage(() => import('./pages/invitation-pages').then((m) => m.SelectCompanyPage));

function page(Component: ComponentType) {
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
        <Route path="signin" element={page(SignInPage)} />
        <Route path="reset-password" element={page(ResetPasswordPage)} />
        <Route
          path="reset-password/check-email"
          element={page(ResetPasswordCheckEmailPage)}
        />
      </Route>
      <Route
        element={
          <RequireGuest>
            <BrandedLayout wide />
          </RequireGuest>
        }
      >
        <Route path="signup" element={page(SignUpPage)} />
      </Route>
      {/* Signed in or not: the links of the e-mails (the invitation joins the current user,
          or creates one; the reset of a password works the same signed in) */}
      <Route element={<BrandedLayout />}>
        <Route path="accept-invite" element={page(AcceptInvitationPage)} />
        <Route path="change-password" element={page(ChangePasswordPage)} />
        <Route
          path="reset-password/changed"
          element={page(ResetPasswordChangedPage)}
        />
      </Route>
      <Route element={<RequireAuth />}>
        <Route element={<BrandedLayout />}>
          <Route path="select-company" element={page(SelectCompanyPage)} />
        </Route>
      </Route>
      <Route index element={<Navigate to="signin" replace />} />
      <Route path="*" element={<Navigate to="signin" replace />} />
    </Route>
  );
}
