import { Navigate, Route, Routes } from 'react-router-dom';
import { authRoutes } from '@/auth/auth-routes';
import { RequireAuth } from '@/auth/require-auth';
import { RequirePermission } from '@/auth/require-permission';
import { menuPages, MENU_SIDEBAR } from '@/config/menu.config';
import { Demo6Layout } from '@/layouts/demo6';
import { useErpMenu } from '@/layouts/demo6/use-erp-menu';
import { DashboardPage } from '@/pages/dashboard/dashboard-page';
import { ComingSoonPage, NotFoundPage } from '@/pages/errors/error-pages';
import { PartnersPage } from '@/pages/registry/partners-page';

/** The pages done; the other pages of the menu are placeholders of the later phases. */
const DONE = new Set(['/', '/registry/partners']);

/** The permission of a path in the menu (any of a list). */
function permissionOf(path: string): string | string[] | undefined {
  const find = (items: typeof MENU_SIDEBAR): string | string[] | undefined => {
    for (const item of items) {
      if (item.path === path) return item.permission;
      const found = item.children && find(item.children);
      if (found) return found;
    }
    return undefined;
  };
  return find(MENU_SIDEBAR);
}

const placeholders = menuPages(MENU_SIDEBAR)
  .map((page) => page.path)
  .filter((path) => !DONE.has(path));

/** The account pages of the user menu, done in phase 7. */
const ACCOUNT = ['/account/profile', '/account/security', '/account/sessions'];

/** The dashboard; a user without it starts at the first page of the menu they can open. */
function HomePage() {
  const { sidebar } = useErpMenu();
  const first = menuPages(sidebar)[0]?.path;
  if (first === '/') return <DashboardPage />;
  return first ? <Navigate to={first} replace /> : <NotFoundPage />;
}

export function AppRoutingSetup() {
  return (
    <Routes>
      {authRoutes()}
      <Route element={<RequireAuth />}>
        <Route element={<Demo6Layout />}>
          <Route index element={<HomePage />} />
          <Route
            path="registry/partners"
            element={
              <RequirePermission permission="partners.read">
                <PartnersPage />
              </RequirePermission>
            }
          />
          {placeholders.map((path) => (
            <Route
              key={path}
              path={path.slice(1)}
              element={
                <RequirePermission permission={permissionOf(path)}>
                  <ComingSoonPage />
                </RequirePermission>
              }
            />
          ))}
          {ACCOUNT.map((path) => (
            <Route key={path} path={path.slice(1)} element={<ComingSoonPage />} />
          ))}
          <Route path="404" element={<NotFoundPage />} />
          <Route path="*" element={<NotFoundPage />} />
        </Route>
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
