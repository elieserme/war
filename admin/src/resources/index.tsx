import type { ReactNode } from "react";
import type { ResourceProps } from "@refinedev/core";
import { Route } from "react-router-dom";

import {
  AccountBalanceOutlined,
  AccountBalanceWalletOutlined,
  AssessmentOutlined,
  BuildOutlined,
  BusinessOutlined,
  CategoryOutlined,
  DirectionsCarOutlined,
  Inventory2Outlined,
  LocalShippingOutlined,
  PaletteOutlined,
  PeopleOutlined,
  PointOfSaleOutlined,
  ShoppingCartOutlined,
  StoreOutlined,
  WarehouseOutlined,
} from "@mui/icons-material";

import { CrudForm } from "../crud/CrudForm";
import { CrudList, routeOf } from "../crud/CrudList";
import { CrudShow } from "../crud/CrudShow";
import { permissionCode } from "../history";
import { CrudTrash } from "../crud/CrudTrash";
import { SHOW_ROUTES } from "../crud/display";
import type { ResourceDef } from "../crud/types";
import { i18n } from "../i18n";
import { MyCashPage } from "../pages/ops/MyCashPage";
import { PrintPage } from "../pages/ops/PrintPage";
import { ReportPage, ReportsPage } from "../pages/ops/ReportsPage";
import { ServiceOrderBoard } from "../pages/ops/ServiceOrderBoard";
import { StockAdjustmentPage } from "../pages/ops/StockAdjustmentPage";
import { purchaseOrders, purchaseReceipts, salesOrders, serviceOrders } from "./documents";
import {
  costCenters,
  financialAccounts,
  financialCategories,
  financialTitles,
  financialTransactions,
  financialTransfers,
  paymentMethods,
  paymentTerms,
} from "./finance";
import { cashSessions, installments } from "./operations";
import { categories, partners, products, units, warehouses } from "./registers";
import { balances, inventoryCounts, movements, transfers } from "./stock";

/** A group of the menu (05 §9) and its entries, in order. */
interface Group {
  name: string;
  icon: ReactNode;
  entries: (ResourceDef | ResourceProps)[];
}

// Any of the permissions shows the entry in the menu
const page = (name: string, list: string, permissions: string[]): ResourceProps => ({
  name,
  list,
  meta: { label: i18n.t(`menu.${name}`), permissions },
});

const isDef = (entry: ResourceDef | ResourceProps): entry is ResourceDef => "fields" in entry;

// The colors, brands and stores have their own pages (they came before the definitions)
const legacy = (name: string, icon: ReactNode): ResourceProps => ({
  name,
  list: `/${name}`,
  create: `/${name}/create`,
  edit: `/${name}/edit/:id`,
  show: `/${name}/show/:id`,
  meta: { label: i18n.t(`${name}.${name}`), icon, permissions: [`${name}.read`] },
});

export const GROUPS: Group[] = [
  {
    name: "sales",
    icon: <PointOfSaleOutlined />,
    entries: [salesOrders, page("cash", "/cash", ["cash_sessions.open"]), cashSessions],
  },
  {
    name: "services",
    icon: <BuildOutlined />,
    entries: [page("service-orders-board", "/service-orders/board", ["service_orders.read"]), serviceOrders],
  },
  {
    name: "stock",
    icon: <WarehouseOutlined />,
    entries: [balances, movements, page("stock-adjustments", "/stock/adjustments", ["stock.adjust"]), transfers, inventoryCounts, warehouses],
  },
  {
    name: "purchases",
    icon: <LocalShippingOutlined />,
    entries: [purchaseOrders, purchaseReceipts],
  },
  {
    name: "finance",
    icon: <AccountBalanceOutlined />,
    entries: [
      installments,
      financialTitles,
      financialTransactions,
      financialTransfers,
      financialAccounts,
      financialCategories,
      costCenters,
      paymentMethods,
      paymentTerms,
    ],
  },
  {
    name: "registers",
    icon: <CategoryOutlined />,
    entries: [
      partners,
      products,
      categories,
      legacy("brands", <DirectionsCarOutlined />),
      units,
      legacy("colors", <PaletteOutlined />),
    ],
  },
  {
    name: "reports",
    icon: <AssessmentOutlined />,
    entries: [page("reports", "/reports", ["reports.sales", "reports.stock", "reports.financial"])],
  },
  {
    name: "company",
    icon: <BusinessOutlined />,
    entries: [legacy("stores", <StoreOutlined />)],
  },
];

const ICONS: Record<string, ReactNode> = {
  "sales-orders": <ShoppingCartOutlined />,
  cash: <AccountBalanceWalletOutlined />,
  partners: <PeopleOutlined />,
  products: <Inventory2Outlined />,
};

const DEFS = GROUPS.flatMap((group) => group.entries).filter(isDef);

// The detail of each resource, for the links of the lists
DEFS.filter((def) => !def.listOnly).forEach((def) => {
  SHOW_ROUTES[def.name] = routeOf(def);
});
SHOW_ROUTES.brands = "/brands";
SHOW_ROUTES.stores = "/stores";
SHOW_ROUTES.colors = "/colors";

const permissionsOf = (entry: ResourceDef | ResourceProps): string[] =>
  isDef(entry) ? (entry.menuPermissions ?? [permissionCode(entry.permission, "read")]) : (entry.meta?.permissions as string[]);

/**
 * The permissions that show each entry of the menu (any of them): a group shows when
 * one of its entries does (read by the accessControlProvider).
 */
export const MENU_PERMISSIONS: Record<string, string[]> = {
  dashboard: ["dashboard.read"],
  ...Object.fromEntries(
    GROUPS.flatMap((group) => [
      [`group-${group.name}`, group.entries.flatMap(permissionsOf)],
      ...group.entries.map((entry) => [entry.name, permissionsOf(entry)]),
    ]),
  ),
};

/** The resources of refine: the groups of the menu and their entries. */
export const MENU: ResourceProps[] = GROUPS.flatMap((group) => [
  { name: `group-${group.name}`, meta: { label: i18n.t(`menu.groups.${group.name}`), icon: group.icon } },
  ...group.entries.map((entry): ResourceProps => {
    if (!isDef(entry)) {
      return { ...entry, meta: { ...entry.meta, parent: `group-${group.name}`, icon: entry.meta?.icon ?? ICONS[entry.name] } };
    }
    const route = routeOf(entry);
    return {
      name: entry.name,
      list: route,
      ...(entry.listOnly
        ? {}
        : {
            create: entry.canCreate === false ? undefined : `${route}/create`,
            edit: entry.canEdit === false ? undefined : `${route}/edit/:id`,
            show: `${route}/show/:id`,
          }),
      meta: { label: i18n.t(`${entry.key}.titles.list`), parent: `group-${group.name}`, icon: ICONS[entry.name], canDelete: entry.canDelete !== false },
    };
  }),
]);

/** The routes of the pages made from the definitions, and of the operation pages. */
export const resourceRoutes = () => [
  ...DEFS.flatMap((def) => {
    const route = routeOf(def);
    const routes = [<Route key={route} path={route} element={<CrudList def={def} />} />];
    if (def.listOnly) return routes;
    if (def.canCreate !== false) routes.push(<Route key={`${route}/create`} path={`${route}/create`} element={<CrudForm key="create" def={def} action="create" />} />);
    if (def.canEdit !== false) routes.push(<Route key={`${route}/edit`} path={`${route}/edit/:id`} element={<CrudForm key="edit" def={def} action="edit" />} />);
    routes.push(<Route key={`${route}/show`} path={`${route}/show/:id`} element={<CrudShow def={def} />} />);
    if (def.audited !== false) routes.push(<Route key={`${route}/trash`} path={`${route}/trash`} element={<CrudTrash def={def} />} />);
    return routes;
  }),
  <Route key="cash" path="/cash" element={<MyCashPage />} />,
  <Route key="board" path="/service-orders/board" element={<ServiceOrderBoard />} />,
  <Route key="adjustments" path="/stock/adjustments" element={<StockAdjustmentPage />} />,
  <Route key="reports" path="/reports" element={<ReportsPage />} />,
  <Route key="report" path="/reports/:id" element={<ReportPage />} />,
];

/** Printable documents, outside the layout of the panel. */
export const printRoutes = () => [
  <Route key="print-sales" path="/sales-orders/print/:id" element={<PrintPage resource="sales-orders" />} />,
  <Route key="print-os" path="/service-orders/print/:id" element={<PrintPage resource="service-orders" />} />,
];
