import { ReactNode } from 'react';
import { Navigate, Route, Routes } from 'react-router-dom';
import { authRoutes } from '@/auth/auth-routes';
import { RequireAuth } from '@/auth/require-auth';
import { RequirePermission } from '@/auth/require-permission';
import { menuPages, MENU_SIDEBAR } from '@/config/menu.config';
import { Demo6Layout } from '@/layouts/demo6';
import { useErpMenu } from '@/layouts/demo6/use-erp-menu';
import { DashboardPage } from '@/pages/dashboard/dashboard-page';
import { ComingSoonPage, NotFoundPage } from '@/pages/errors/error-pages';
import { CategoriesPage } from '@/pages/registry/categories/categories-page';
import { CategoryTrashPage } from '@/pages/registry/categories/category-trash-page';
import { PartnerFormPage } from '@/pages/registry/partners/partner-form-page';
import { PartnerPage } from '@/pages/registry/partners/partner-page';
import { PartnerTrashPage } from '@/pages/registry/partners/partner-trash-page';
import { PartnersPage } from '@/pages/registry/partners/partners-page';
import { ProductPage } from '@/pages/registry/products/product-page';
import { ProductTrashPage } from '@/pages/registry/products/product-trash-page';
import { ProductsPage } from '@/pages/registry/products/products-page';
import { PosPage } from '@/pages/pos/pos-page';
import { SaleFormPage } from '@/pages/sales/sale-form-page';
import { SalePage } from '@/pages/sales/sale-page';
import { SalePrintPage } from '@/pages/sales/sale-print-page';
import { SalesPage } from '@/pages/sales/sales-page';
import { BoardPage } from '@/pages/service-orders/board-page';
import { ServiceOrderFormPage } from '@/pages/service-orders/service-order-form-page';
import { ServiceOrderPage } from '@/pages/service-orders/service-order-page';
import { ServiceOrderPrintPage } from '@/pages/service-orders/service-order-print-page';
import { ServiceOrdersPage } from '@/pages/service-orders/service-orders-page';
import { StoreProvider } from '@/providers/store-provider';
import { ConfirmProvider } from '@/components/erp/confirm-dialog';

/** The pages done; the other pages of the menu are placeholders of the later phases. */
const DONE = new Set(['/', '/registry/partners', '/registry/products', '/registry/categories', '/pos', '/sales/new', '/sales/orders', '/sales/quotes', '/service-orders/board', '/service-orders', '/service-orders/new']);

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

/** A route of a page that needs a permission. */
function guarded(path: string, permission: string, element: ReactNode) {
  return <Route key={path} path={path} element={<RequirePermission permission={permission}>{element}</RequirePermission>} />;
}

/** The pages outside the layout (the PDV, the prints): the providers of the layout only. */
function Bare({ children }: { children: ReactNode }) {
  return (
    <StoreProvider>
      <ConfirmProvider>{children}</ConfirmProvider>
    </StoreProvider>
  );
}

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
        {guarded('pos', 'sales.create', <Bare><PosPage /></Bare>)}
        {guarded('print/sales/:id', 'sales.read', <SalePrintPage />)}
        {guarded('print/service-orders/:id', 'service_orders.read', <ServiceOrderPrintPage />)}
        <Route element={<Demo6Layout />}>
          <Route index element={<HomePage />} />
          {guarded('registry/partners', 'partners.read', <PartnersPage />)}
          {guarded('registry/partners/new', 'partners.create', <PartnerFormPage />)}
          {guarded('registry/partners/trash', 'partners.trash', <PartnerTrashPage />)}
          {guarded('registry/partners/:id', 'partners.read', <PartnerPage />)}
          {guarded('registry/partners/:id/edit', 'partners.update', <PartnerFormPage />)}
          {guarded('registry/categories', 'categories.read', <CategoriesPage />)}
          {guarded('registry/categories/trash', 'categories.trash', <CategoryTrashPage />)}
          {guarded('registry/products', 'products.read', <ProductsPage />)}
          {guarded('registry/products/new', 'products.create', <ProductPage />)}
          {guarded('registry/products/trash', 'products.trash', <ProductTrashPage />)}
          {guarded('registry/products/:id', 'products.read', <ProductPage />)}
          {guarded('sales/new', 'sales.create', <SaleFormPage />)}
          {guarded('sales/orders', 'sales.read', <SalesPage />)}
          {guarded('sales/quotes', 'sales.read', <SalesPage quotes key="quotes" />)}
          {guarded('sales/orders/:id', 'sales.read', <SalePage />)}
          {guarded('sales/orders/:id/edit', 'sales.update', <SaleFormPage />)}
          {guarded('service-orders/board', 'service_orders.read', <BoardPage />)}
          {guarded('service-orders', 'service_orders.read', <ServiceOrdersPage />)}
          {guarded('service-orders/new', 'service_orders.create', <ServiceOrderFormPage />)}
          {guarded('service-orders/:id', 'service_orders.read', <ServiceOrderPage />)}
          {guarded('service-orders/:id/edit', 'service_orders.update', <ServiceOrderFormPage />)}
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
