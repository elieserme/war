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
import { AdjustmentPage } from '@/pages/inventory/adjustment-page';
import { BalancesPage } from '@/pages/inventory/balances-page';
import { CountFormPage, CountPage, CountsPage } from '@/pages/inventory/counts-page';
import { MovementsPage } from '@/pages/inventory/movements-page';
import { TransferFormPage, TransferPage, TransfersPage } from '@/pages/inventory/transfers-page';
import { PurchaseFormPage } from '@/pages/purchasing/purchase-form-page';
import { PurchasePage } from '@/pages/purchasing/purchase-page';
import { PurchasesPage } from '@/pages/purchasing/purchases-page';
import { AccountsPage, StatementPage } from '@/pages/finance/accounts-page';
import { CashPage, CashSessionPage } from '@/pages/finance/cash-page';
import { InstallmentsPage } from '@/pages/finance/installments-page';
import { TitleFormPage } from '@/pages/finance/title-form-page';
import { TitlePage } from '@/pages/finance/title-page';
import { FinanceTransfersPage } from '@/pages/finance/transfers-page';
import { ProfilePage, SecurityPage, SessionsPage } from '@/pages/account/account-pages';
import { CostCentersPage, CostCenterTrashPage, FinancialAccountsPage, FinancialAccountTrashPage } from '@/pages/registry/finance-registers';
import { ReportPage } from '@/pages/reports/report-page';
import { ReportsPage } from '@/pages/reports/reports-page';
import { StoreProvider } from '@/providers/store-provider';
import { ConfirmProvider } from '@/components/erp/confirm-dialog';

/** The pages done; the other pages of the menu are placeholders of the later phases. */
const DONE = new Set(['/', '/registry/partners', '/registry/products', '/registry/categories', '/pos', '/sales/new', '/sales/orders', '/sales/quotes', '/service-orders/board', '/service-orders', '/service-orders/new', '/inventory/balances', '/inventory/movements', '/inventory/adjustments', '/inventory/transfers', '/inventory/counts', '/purchasing/orders', '/purchasing/receipts', '/finance/receivables', '/finance/payables', '/finance/accounts', '/finance/cash-sessions', '/finance/transfers', '/reports', '/registry/financial-accounts', '/registry/cost-centers']);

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

/** A route of a page that needs a permission. */
function guarded(path: string, permission: string | string[], element: ReactNode) {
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
          {guarded('inventory/balances', 'stock.read', <BalancesPage />)}
          {guarded('inventory/movements', 'stock.read', <MovementsPage />)}
          {guarded('inventory/adjustments', 'stock.adjust', <AdjustmentPage />)}
          {guarded('inventory/transfers', 'stock.transfer', <TransfersPage />)}
          {guarded('inventory/transfers/new', 'stock.transfer', <TransferFormPage />)}
          {guarded('inventory/transfers/:id', 'stock.transfer', <TransferPage />)}
          {guarded('inventory/transfers/:id/edit', 'stock.transfer', <TransferFormPage />)}
          {guarded('inventory/counts', 'stock.inventory', <CountsPage />)}
          {guarded('inventory/counts/new', 'stock.inventory', <CountFormPage />)}
          {guarded('inventory/counts/:id', 'stock.inventory', <CountPage />)}
          {guarded('purchasing/orders', 'purchase_orders.read', <PurchasesPage kind="order" key="orders" />)}
          {guarded('purchasing/orders/new', 'purchase_orders.create', <PurchaseFormPage kind="order" key="new-order" />)}
          {guarded('purchasing/orders/:id', 'purchase_orders.read', <PurchasePage kind="order" key="order" />)}
          {guarded('purchasing/orders/:id/edit', 'purchase_orders.update', <PurchaseFormPage kind="order" key="edit-order" />)}
          {guarded('purchasing/receipts', 'purchase_receipts.read', <PurchasesPage kind="receipt" key="receipts" />)}
          {guarded('purchasing/receipts/new', 'purchase_receipts.create', <PurchaseFormPage kind="receipt" key="new-receipt" />)}
          {guarded('purchasing/receipts/:id', 'purchase_receipts.read', <PurchasePage kind="receipt" key="receipt" />)}
          {guarded('finance/receivables', 'financial_titles.read', <InstallmentsPage kind="receivable" key="receivable" />)}
          {guarded('finance/payables', 'financial_titles.read', <InstallmentsPage kind="payable" key="payable" />)}
          {guarded('finance/titles/new', 'financial_titles.create', <TitleFormPage />)}
          {guarded('finance/titles/:id', 'financial_titles.read', <TitlePage />)}
          {guarded('finance/titles/:id/edit', 'financial_titles.update', <TitleFormPage />)}
          {guarded('finance/accounts', 'financial_accounts.read', <AccountsPage />)}
          {guarded('finance/accounts/:id', 'financial_transactions.read', <StatementPage />)}
          {guarded('finance/cash-sessions', ['cash_sessions.open', 'cash_sessions.read_all'], <CashPage />)}
          {guarded('finance/cash-sessions/:id', ['cash_sessions.open', 'cash_sessions.read_all'], <CashSessionPage />)}
          {guarded('finance/transfers', 'financial_transfers.read', <FinanceTransfersPage />)}
          {guarded('reports', ['reports.sales', 'reports.stock', 'reports.financial', 'products.read'], <ReportsPage />)}
          {guarded('reports/:id', ['reports.sales', 'reports.stock', 'reports.financial', 'products.read'], <ReportPage />)}
          {guarded('registry/financial-accounts', 'financial_accounts.read', <FinancialAccountsPage />)}
          {guarded('registry/financial-accounts/trash', 'financial_accounts.trash', <FinancialAccountTrashPage />)}
          {guarded('registry/cost-centers', 'cost_centers.read', <CostCentersPage />)}
          {guarded('registry/cost-centers/trash', 'cost_centers.trash', <CostCenterTrashPage />)}
          {guarded('purchasing/receipts/:id/edit', 'purchase_receipts.update', <PurchaseFormPage kind="receipt" key="edit-receipt" />)}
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
          <Route path="account/profile" element={<ProfilePage />} />
          <Route path="account/security" element={<SecurityPage />} />
          <Route path="account/sessions" element={<SessionsPage />} />
          <Route path="404" element={<NotFoundPage />} />
          <Route path="*" element={<NotFoundPage />} />
        </Route>
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
