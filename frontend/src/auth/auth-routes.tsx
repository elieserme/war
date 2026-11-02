import { Navigate, Route } from 'react-router-dom';
import { BrandedLayout } from './layouts/branded';
import { AcceptInvitationPage, SelectCompanyPage } from './pages/invitation-pages';
import {
  ChangePasswordPage,
  ResetPasswordChangedPage,
  ResetPasswordCheckEmailPage,
  ResetPasswordPage,
} from './pages/reset-password-pages';
import { SignInPage } from './pages/signin-page';
import { SignUpPage } from './pages/signup-page';
import { RequireAuth, RequireGuest } from './require-auth';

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
        <Route path="signin" element={<SignInPage />} />
        <Route path="reset-password" element={<ResetPasswordPage />} />
        <Route path="reset-password/check-email" element={<ResetPasswordCheckEmailPage />} />
      </Route>
      <Route
        element={
          <RequireGuest>
            <BrandedLayout wide />
          </RequireGuest>
        }
      >
        <Route path="signup" element={<SignUpPage />} />
      </Route>
      {/* Signed in or not: the links of the e-mails (the invitation joins the current user,
          or creates one; the reset of a password works the same signed in) */}
      <Route element={<BrandedLayout />}>
        <Route path="accept-invite" element={<AcceptInvitationPage />} />
        <Route path="change-password" element={<ChangePasswordPage />} />
        <Route path="reset-password/changed" element={<ResetPasswordChangedPage />} />
      </Route>
      <Route element={<RequireAuth />}>
        <Route element={<BrandedLayout />}>
          <Route path="select-company" element={<SelectCompanyPage />} />
        </Route>
      </Route>
      <Route index element={<Navigate to="signin" replace />} />
      <Route path="*" element={<Navigate to="signin" replace />} />
    </Route>
  );
}
