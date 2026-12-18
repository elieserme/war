/**
 * Every route of the app. The tree: the auth pages (signin, signup...) open to anyone; then,
 * signed in (RequireAuth), the pages without the layout (the PDV, the prints) and the pages
 * inside the layout (sidebar, header). Each page is guarded by its permission
 * (RequirePermission), which hides it from who cannot open it; the API checks again.
 *
 * A new page:
 *  1. the page under src/pages, and its lazyPage import below (a chunk of its own);
 *  2. its route, guarded('<path>', '<permission>', <Page />), inside AppLayout;
 *  3. its menu item in config/menu.config.tsx, with the same permission (the sidebar, the
 *     breadcrumb and the search come from there);
 *  4. its path in DONE: a menu path not in DONE shows the "coming soon" page.
 */
import { ReactNode, Suspense } from 'react';
import { authRoutes } from '@/auth/auth-routes';
import { RequireAuth } from '@/auth/require-auth';
import { RequirePermission } from '@/auth/require-permission';
import { AppLayout } from '@/layouts/app';
import { useErpMenu } from '@/layouts/app/use-erp-menu';
import { ComingSoonPage, NotFoundPage } from '@/pages/errors/error-pages';
import { Navigate, Route, Routes } from 'react-router';
import { MENU_SIDEBAR, menuPages } from '@/config/menu.config';
import { lazyPage } from '@/lib/lazy-page';
import { StoreProvider } from '@/providers/store-provider';
import { ConfirmProvider } from '@/components/erp/confirm-dialog';
import { PageFallback } from '@/components/erp/page-fallback';

// Each page is a chunk of its own, loaded when it is opened (the layout shows a skeleton meanwhile)
const DashboardPage = lazyPage(() =>
  import('@/pages/dashboard/dashboard-page').then((m) => m.DashboardPage),
);
const CategoriesPage = lazyPage(() =>
  import('@/pages/registry/categories/categories-page').then(
    (m) => m.CategoriesPage,
  ),
);
const CategoryTrashPage = lazyPage(() =>
  import('@/pages/registry/categories/category-trash-page').then(
    (m) => m.CategoryTrashPage,
  ),
);
const PartnerFormPage = lazyPage(() =>
  import('@/pages/registry/partners/partner-form-page').then(
    (m) => m.PartnerFormPage,
  ),
);
const PartnerPage = lazyPage(() =>
  import('@/pages/registry/partners/partner-page').then((m) => m.PartnerPage),
);
const PartnerTrashPage = lazyPage(() =>
  import('@/pages/registry/partners/partner-trash-page').then(
    (m) => m.PartnerTrashPage,
  ),
);
const PartnersPage = lazyPage(() =>
  import('@/pages/registry/partners/partners-page').then((m) => m.PartnersPage),
);
const ProductPage = lazyPage(() =>
  import('@/pages/registry/products/product-page').then((m) => m.ProductPage),
);
const ProductTrashPage = lazyPage(() =>
  import('@/pages/registry/products/product-trash-page').then(
    (m) => m.ProductTrashPage,
  ),
);
const ProductsPage = lazyPage(() =>
  import('@/pages/registry/products/products-page').then((m) => m.ProductsPage),
);
const PosPage = lazyPage(() =>
  import('@/pages/pos/pos-page').then((m) => m.PosPage),
);
const SaleFormPage = lazyPage(() =>
  import('@/pages/sales/sale-form-page').then((m) => m.SaleFormPage),
);
const SalePage = lazyPage(() =>
  import('@/pages/sales/sale-page').then((m) => m.SalePage),
);
const SalePrintPage = lazyPage(() =>
  import('@/pages/sales/sale-print-page').then((m) => m.SalePrintPage),
);
const PurchasePrintPage = lazyPage(() =>
  import('@/pages/purchasing/purchase-print-page').then((m) => m.PurchasePrintPage),
);
const SalesPage = lazyPage(() =>
  import('@/pages/sales/sales-page').then((m) => m.SalesPage),
);
const BoardPage = lazyPage(() =>
  import('@/pages/service-orders/board-page').then((m) => m.BoardPage),
);
const ServiceOrderFormPage = lazyPage(() =>
  import('@/pages/service-orders/service-order-form-page').then(
    (m) => m.ServiceOrderFormPage,
  ),
);
const ServiceOrderPage = lazyPage(() =>
  import('@/pages/service-orders/service-order-page').then(
    (m) => m.ServiceOrderPage,
  ),
);
const ServiceOrderPrintPage = lazyPage(() =>
  import('@/pages/service-orders/service-order-print-page').then(
    (m) => m.ServiceOrderPrintPage,
  ),
);
const ServiceOrdersPage = lazyPage(() =>
  import('@/pages/service-orders/service-orders-page').then(
    (m) => m.ServiceOrdersPage,
  ),
);
const ServiceOrderQuestionsPage = lazyPage(() =>
  import('@/pages/service-orders/questions-page').then(
    (m) => m.ServiceOrderQuestionsPage,
  ),
);
const ServiceOrderQuestionTrashPage = lazyPage(() =>
  import('@/pages/service-orders/questions-page').then(
    (m) => m.ServiceOrderQuestionTrashPage,
  ),
);
const AdjustmentPage = lazyPage(() =>
  import('@/pages/inventory/adjustment-page').then((m) => m.AdjustmentPage),
);
const BalancesPage = lazyPage(() =>
  import('@/pages/inventory/balances-page').then((m) => m.BalancesPage),
);
const CountFormPage = lazyPage(() =>
  import('@/pages/inventory/counts-page').then((m) => m.CountFormPage),
);
const CountPage = lazyPage(() =>
  import('@/pages/inventory/counts-page').then((m) => m.CountPage),
);
const CountsPage = lazyPage(() =>
  import('@/pages/inventory/counts-page').then((m) => m.CountsPage),
);
const LotsPage = lazyPage(() =>
  import('@/pages/inventory/lots-page').then((m) => m.LotsPage),
);
const LotPage = lazyPage(() =>
  import('@/pages/inventory/lots-page').then((m) => m.LotPage),
);
const MovementsPage = lazyPage(() =>
  import('@/pages/inventory/movements-page').then((m) => m.MovementsPage),
);
const TransferFormPage = lazyPage(() =>
  import('@/pages/inventory/transfers-page').then((m) => m.TransferFormPage),
);
const TransferPage = lazyPage(() =>
  import('@/pages/inventory/transfers-page').then((m) => m.TransferPage),
);
const TransfersPage = lazyPage(() =>
  import('@/pages/inventory/transfers-page').then((m) => m.TransfersPage),
);
const PurchaseFormPage = lazyPage(() =>
  import('@/pages/purchasing/purchase-form-page').then(
    (m) => m.PurchaseFormPage,
  ),
);
const PurchaseImportPage = lazyPage(() =>
  import('@/pages/purchasing/purchase-import-page').then(
    (m) => m.PurchaseImportPage,
  ),
);
const PurchasePage = lazyPage(() =>
  import('@/pages/purchasing/purchase-page').then((m) => m.PurchasePage),
);
const PurchasesPage = lazyPage(() =>
  import('@/pages/purchasing/purchases-page').then((m) => m.PurchasesPage),
);
const AccountsPage = lazyPage(() =>
  import('@/pages/finance/accounts-page').then((m) => m.AccountsPage),
);
const StatementPage = lazyPage(() =>
  import('@/pages/finance/accounts-page').then((m) => m.StatementPage),
);
const CashPage = lazyPage(() =>
  import('@/pages/finance/cash-page').then((m) => m.CashPage),
);
const CashSessionPage = lazyPage(() =>
  import('@/pages/finance/cash-page').then((m) => m.CashSessionPage),
);
const InstallmentsPage = lazyPage(() =>
  import('@/pages/finance/installments-page').then((m) => m.InstallmentsPage),
);
const TitleFormPage = lazyPage(() =>
  import('@/pages/finance/title-form-page').then((m) => m.TitleFormPage),
);
const TitlePage = lazyPage(() =>
  import('@/pages/finance/title-page').then((m) => m.TitlePage),
);
const FinanceTransfersPage = lazyPage(() =>
  import('@/pages/finance/transfers-page').then((m) => m.FinanceTransfersPage),
);
const ProfilePage = lazyPage(() =>
  import('@/pages/account/account-pages').then((m) => m.ProfilePage),
);
const SecurityPage = lazyPage(() =>
  import('@/pages/account/account-pages').then((m) => m.SecurityPage),
);
const SessionsPage = lazyPage(() =>
  import('@/pages/account/account-pages').then((m) => m.SessionsPage),
);
const CompanyPage = lazyPage(() =>
  import('@/pages/settings/company-page').then((m) => m.CompanyPage),
);
const BillingPage = lazyPage(() =>
  import('@/pages/settings/billing-page').then((m) => m.BillingPage),
);
const FiscalDocumentsPage = lazyPage(() =>
  import.meta.env.VITE_FISCAL_NEXT === 'true' ? import('@/pages/fiscal/fiscal-center').then((m)=>m.FiscalCenter) : import('@/pages/fiscal/fiscal-documents-page').then((m) => m.FiscalDocumentsPage),
);
const FiscalPage = lazyPage(() =>
  import.meta.env.VITE_FISCAL_NEXT === 'true'
    ? import('@/pages/settings/fiscal-setup').then((m) => m.FiscalSetup)
    : import('@/pages/settings/fiscal-page').then((m) => m.FiscalPage),
);
const ContractsPage = lazyPage(() =>
  import('@/pages/settings/contracts-page').then((m) => m.ContractsPage),
);
const SupportPage = lazyPage(() =>
  import('@/pages/support/support-pages').then((m) => m.SupportPage),
);
const SupportTicketPage = lazyPage(() =>
  import('@/pages/support/support-pages').then((m) => m.SupportTicketPage),
);
const StoresPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.StoresPage),
);
const StoreTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.StoreTrashPage),
);
const WarehousesPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.WarehousesPage),
);
const WarehouseTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.WarehouseTrashPage),
);
const PaymentMethodsPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.PaymentMethodsPage),
);
const PaymentMethodTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.PaymentMethodTrashPage),
);
const PaymentTermsPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.PaymentTermsPage),
);
const PaymentTermTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.PaymentTermTrashPage),
);
const FinancialCategoriesPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.FinancialCategoriesPage),
);
const FinancialCategoryTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then(
    (m) => m.FinancialCategoryTrashPage,
  ),
);
const RolesPage = lazyPage(() =>
  import('@/pages/settings/roles-page').then((m) => m.RolesPage),
);
const RoleTrashPage = lazyPage(() =>
  import('@/pages/settings/roles-page').then((m) => m.RoleTrashPage),
);
const UnitsPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.UnitsPage),
);
const UnitTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.UnitTrashPage),
);
const BrandsPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.BrandsPage),
);
const BrandTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.BrandTrashPage),
);
const ColorsPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.ColorsPage),
);
const ColorTrashPage = lazyPage(() =>
  import('@/pages/settings/registers').then((m) => m.ColorTrashPage),
);
const CostCentersPage = lazyPage(() =>
  import('@/pages/registry/finance-registers').then((m) => m.CostCentersPage),
);
const CostCenterTrashPage = lazyPage(() =>
  import('@/pages/registry/finance-registers').then(
    (m) => m.CostCenterTrashPage,
  ),
);
const FinancialAccountsPage = lazyPage(() =>
  import('@/pages/registry/finance-registers').then(
    (m) => m.FinancialAccountsPage,
  ),
);
const FinancialAccountTrashPage = lazyPage(() =>
  import('@/pages/registry/finance-registers').then(
    (m) => m.FinancialAccountTrashPage,
  ),
);
const ReportPage = lazyPage(() =>
  import('@/pages/reports/report-page').then((m) => m.ReportPage),
);
const UsersPage = lazyPage(() =>
  import('@/pages/users/users-page').then((m) => m.UsersPage),
);
const ReportsPage = lazyPage(() =>
  import('@/pages/reports/reports-page').then((m) => m.ReportsPage),
);

/** The pages done; the other pages of the menu are placeholders of the later phases. */
const DONE = new Set([
  '/',
  '/registry/partners',
  '/registry/products',
  '/registry/categories',
  '/pos',
  '/sales/new',
  '/sales/orders',
  '/sales/quotes',
  '/service-orders/board',
  '/service-orders',
  '/service-orders/new',
  '/inventory/balances',
  '/inventory/movements',
  '/inventory/lots',
  '/inventory/adjustments',
  '/inventory/transfers',
  '/inventory/counts',
  '/purchasing/orders',
  '/purchasing/receipts',
  '/finance/receivables',
  '/finance/payables',
  '/finance/accounts',
  '/finance/cash-sessions',
  '/finance/transfers',
  '/fiscal/documents',
  '/reports',
  '/registry/financial-accounts',
  '/registry/cost-centers',
  '/settings/company',
  '/settings/billing',
  '/settings/fiscal',
  '/settings/contracts',
  '/settings/service-order-questions',
  '/support',
  '/settings/stores',
  '/settings/warehouses',
  '/settings/payment-methods',
  '/settings/payment-terms',
  '/settings/financial-categories',
  '/settings/roles',
  '/registry/units',
  '/registry/brands',
  '/registry/colors',
  '/users',
]);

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
function guarded(
  path: string,
  permission: string | string[],
  element: ReactNode,
) {
  return (
    <Route
      key={path}
      path={path}
      element={
        <RequirePermission permission={permission}>{element}</RequirePermission>
      }
    />
  );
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
    <Suspense
      fallback={
        <div className="p-6">
          <PageFallback />
        </div>
      }
    >
      <Routes>
        {authRoutes()}
        <Route element={<RequireAuth />}>
          {guarded(
            'pos',
            'sales.create',
            <Bare>
              <PosPage />
            </Bare>,
          )}
          {guarded('print/sales/:id', 'sales.read', <SalePrintPage />)}
          {guarded('print/purchase-orders/:id', 'purchase_orders.read', <PurchasePrintPage />)}
          {guarded(
            'print/service-orders/:id',
            'service_orders.read',
            <ServiceOrderPrintPage />,
          )}
          <Route element={<AppLayout />}>
            <Route index element={<HomePage />} />
            {guarded('registry/partners', 'partners.read', <PartnersPage />)}
            {guarded(
              'registry/partners/new',
              'partners.create',
              <PartnerFormPage />,
            )}
            {guarded(
              'registry/partners/trash',
              'partners.trash',
              <PartnerTrashPage />,
            )}
            {guarded('registry/partners/:id', 'partners.read', <PartnerPage />)}
            {guarded(
              'registry/partners/:id/edit',
              'partners.update',
              <PartnerFormPage />,
            )}
            {guarded(
              'registry/categories',
              'categories.read',
              <CategoriesPage />,
            )}
            {guarded(
              'registry/categories/trash',
              'categories.trash',
              <CategoryTrashPage />,
            )}
            {guarded('registry/products', 'products.read', <ProductsPage />)}
            {guarded(
              'registry/products/new',
              'products.create',
              <ProductPage />,
            )}
            {guarded(
              'registry/products/trash',
              'products.trash',
              <ProductTrashPage />,
            )}
            {guarded('registry/products/:id', 'products.read', <ProductPage />)}
            {guarded('sales/new', 'sales.create', <SaleFormPage />)}
            {guarded('sales/orders', 'sales.read', <SalesPage />)}
            {guarded(
              'sales/quotes',
              'sales.read',
              <SalesPage quotes key="quotes" />,
            )}
            {guarded('sales/orders/:id', 'sales.read', <SalePage />)}
            {guarded('sales/orders/:id/edit', 'sales.update', <SaleFormPage />)}
            {guarded(
              'service-orders/board',
              'service_orders.read',
              <BoardPage />,
            )}
            {guarded(
              'service-orders',
              'service_orders.read',
              <ServiceOrdersPage />,
            )}
            {guarded(
              'service-orders/new',
              'service_orders.create',
              <ServiceOrderFormPage />,
            )}
            {guarded(
              'service-orders/:id',
              'service_orders.read',
              <ServiceOrderPage />,
            )}
            {guarded(
              'service-orders/:id/edit',
              'service_orders.update',
              <ServiceOrderFormPage />,
            )}
            {guarded('inventory/balances', 'stock.read', <BalancesPage />)}
            {guarded('inventory/movements', 'stock.read', <MovementsPage />)}
            {guarded('inventory/lots', 'stock.read', <LotsPage />)}
            {guarded('inventory/lots/:id', 'stock.read', <LotPage />)}
            {guarded(
              'inventory/adjustments',
              'stock.adjust',
              <AdjustmentPage />,
            )}
            {guarded(
              'inventory/transfers',
              'stock.transfer',
              <TransfersPage />,
            )}
            {guarded(
              'inventory/transfers/new',
              'stock.transfer',
              <TransferFormPage />,
            )}
            {guarded(
              'inventory/transfers/:id',
              'stock.transfer',
              <TransferPage />,
            )}
            {guarded(
              'inventory/transfers/:id/edit',
              'stock.transfer',
              <TransferFormPage />,
            )}
            {guarded('inventory/counts', 'stock.inventory', <CountsPage />)}
            {guarded(
              'inventory/counts/new',
              'stock.inventory',
              <CountFormPage />,
            )}
            {guarded('inventory/counts/:id', 'stock.inventory', <CountPage />)}
            {guarded(
              'purchasing/orders',
              'purchase_orders.read',
              <PurchasesPage kind="order" key="orders" />,
            )}
            {guarded(
              'purchasing/orders/new',
              'purchase_orders.create',
              <PurchaseFormPage kind="order" key="new-order" />,
            )}
            {guarded(
              'purchasing/orders/:id',
              'purchase_orders.read',
              <PurchasePage kind="order" key="order" />,
            )}
            {guarded(
              'purchasing/orders/:id/edit',
              'purchase_orders.update',
              <PurchaseFormPage kind="order" key="edit-order" />,
            )}
            {guarded(
              'purchasing/receipts',
              'purchase_receipts.read',
              <PurchasesPage kind="receipt" key="receipts" />,
            )}
            {guarded(
              'purchasing/receipts/new',
              'purchase_receipts.create',
              <PurchaseFormPage kind="receipt" key="new-receipt" />,
            )}
            {guarded(
              'purchasing/receipts/import',
              'purchase_receipts.create',
              <PurchaseImportPage />,
            )}
            {guarded(
              'purchasing/receipts/:id',
              'purchase_receipts.read',
              <PurchasePage kind="receipt" key="receipt" />,
            )}
            {guarded(
              'finance/receivables',
              'financial_titles.read',
              <InstallmentsPage kind="receivable" key="receivable" />,
            )}
            {guarded(
              'finance/payables',
              'financial_titles.read',
              <InstallmentsPage kind="payable" key="payable" />,
            )}
            {guarded(
              'finance/titles/new',
              'financial_titles.create',
              <TitleFormPage />,
            )}
            {guarded(
              'finance/titles/:id',
              'financial_titles.read',
              <TitlePage />,
            )}
            {guarded(
              'finance/titles/:id/edit',
              'financial_titles.update',
              <TitleFormPage />,
            )}
            {guarded(
              'finance/accounts',
              'financial_accounts.read',
              <AccountsPage />,
            )}
            {guarded(
              'finance/accounts/:id',
              'financial_transactions.read',
              <StatementPage />,
            )}
            {guarded(
              'finance/cash-sessions',
              ['cash_sessions.open', 'cash_sessions.read_all'],
              <CashPage />,
            )}
            {guarded(
              'finance/cash-sessions/:id',
              ['cash_sessions.open', 'cash_sessions.read_all'],
              <CashSessionPage />,
            )}
            {guarded(
              'finance/transfers',
              'financial_transfers.read',
              <FinanceTransfersPage />,
            )}
            {guarded('users', 'users.read', <UsersPage />)}
            {guarded(
              'reports',
              [
                'reports.sales',
                'reports.stock',
                'reports.financial',
                'products.read',
              ],
              <ReportsPage />,
            )}
            {guarded(
              'reports/:id',
              [
                'reports.sales',
                'reports.stock',
                'reports.financial',
                'products.read',
              ],
              <ReportPage />,
            )}
            {guarded(
              'registry/financial-accounts',
              'financial_accounts.read',
              <FinancialAccountsPage />,
            )}
            {guarded(
              'registry/financial-accounts/trash',
              'financial_accounts.trash',
              <FinancialAccountTrashPage />,
            )}
            {guarded(
              'registry/cost-centers',
              'cost_centers.read',
              <CostCentersPage />,
            )}
            {guarded(
              'registry/cost-centers/trash',
              'cost_centers.trash',
              <CostCenterTrashPage />,
            )}
            {guarded('settings/company', 'company.read', <CompanyPage />)}
            {guarded('settings/fiscal', 'fiscal.read', <FiscalPage />)}
            {guarded(
              'settings/contracts',
              'contract_templates.read',
              <ContractsPage />,
            )}
            {guarded(
              'settings/service-order-questions',
              'service_order_questions.read',
              <ServiceOrderQuestionsPage />,
            )}
            {guarded(
              'settings/service-order-questions/trash',
              'service_order_questions.trash',
              <ServiceOrderQuestionTrashPage />,
            )}
            {guarded('fiscal/documents', 'fiscal.read', <FiscalDocumentsPage />)}
            {guarded('settings/billing', 'billing.manage', <BillingPage />)}
            {guarded('settings/stores', 'stores.read', <StoresPage />)}
            {guarded(
              'settings/stores/trash',
              'stores.trash',
              <StoreTrashPage />,
            )}
            {guarded(
              'settings/warehouses',
              'warehouses.read',
              <WarehousesPage />,
            )}
            {guarded(
              'settings/warehouses/trash',
              'warehouses.trash',
              <WarehouseTrashPage />,
            )}
            {guarded(
              'settings/payment-methods',
              'payment_methods.read',
              <PaymentMethodsPage />,
            )}
            {guarded(
              'settings/payment-methods/trash',
              'payment_methods.trash',
              <PaymentMethodTrashPage />,
            )}
            {guarded(
              'settings/payment-terms',
              'payment_terms.read',
              <PaymentTermsPage />,
            )}
            {guarded(
              'settings/payment-terms/trash',
              'payment_terms.trash',
              <PaymentTermTrashPage />,
            )}
            {guarded(
              'settings/financial-categories',
              'financial_categories.read',
              <FinancialCategoriesPage />,
            )}
            {guarded(
              'settings/financial-categories/trash',
              'financial_categories.trash',
              <FinancialCategoryTrashPage />,
            )}
            {guarded('settings/roles', 'roles.read', <RolesPage />)}
            {guarded('settings/roles/trash', 'roles.delete', <RoleTrashPage />)}
            {guarded('registry/units', 'units.read', <UnitsPage />)}
            {guarded('registry/units/trash', 'units.trash', <UnitTrashPage />)}
            {guarded('registry/brands', 'brands.read', <BrandsPage />)}
            {guarded(
              'registry/brands/trash',
              'brands.trash',
              <BrandTrashPage />,
            )}
            {guarded('registry/colors', 'colors.read', <ColorsPage />)}
            {guarded(
              'registry/colors/trash',
              'colors.trash',
              <ColorTrashPage />,
            )}
            {guarded(
              'purchasing/receipts/:id/edit',
              'purchase_receipts.update',
              <PurchaseFormPage kind="receipt" key="edit-receipt" />,
            )}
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
            {/* Every member opens tickets (04 §15): no permission */}
            <Route path="support" element={<SupportPage />} />
            <Route path="support/:id" element={<SupportTicketPage />} />
            <Route path="404" element={<NotFoundPage />} />
            <Route path="*" element={<NotFoundPage />} />
          </Route>
        </Route>
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
    </Suspense>
  );
}
