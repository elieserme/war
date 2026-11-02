/**
 * The menu of the ERP (06 §6): MENU_SIDEBAR in the sidebar and the breadcrumb of the toolbar,
 * MENU_ROOT in the module switcher of the sidebar header. Each item declares its permission;
 * filterMenu leaves out what the user cannot open.
 */
import {
  BarChart3,
  Boxes,
  ClipboardList,
  ExternalLink,
  LayoutDashboard,
  ShoppingBag,
  ShoppingCart,
  Users,
  Wallet,
  Wrench,
} from 'lucide-react';
import { generalSettings } from './general.config';
import { type MenuConfig, type MenuItem } from './types';

// The price list asks products.read only: whoever sees the products can print it
const REPORTS = ['reports.sales', 'reports.stock', 'reports.financial', 'products.read'];

export const MENU_SIDEBAR: MenuConfig = [
  { title: 'Dashboard', icon: LayoutDashboard, path: '/', permission: 'dashboard.read' },
  {
    title: 'Vendas',
    icon: ShoppingCart,
    rootPath: '/sales',
    children: [
      { title: 'PDV', path: '/pos', permission: 'sales.create' },
      { title: 'Nova venda', path: '/sales/new', permission: 'sales.create' },
      { title: 'Pedidos', path: '/sales/orders', permission: 'sales.read' },
      { title: 'Orçamentos', path: '/sales/quotes', permission: 'sales.read' },
    ],
  },
  {
    title: 'Ordens de serviço',
    icon: Wrench,
    rootPath: '/service-orders',
    children: [
      { title: 'Quadro', path: '/service-orders/board', permission: 'service_orders.read' },
      { title: 'Lista', path: '/service-orders', permission: 'service_orders.read' },
      { title: 'Nova OS', path: '/service-orders/new', permission: 'service_orders.create' },
    ],
  },
  {
    title: 'Estoque',
    icon: Boxes,
    rootPath: '/inventory',
    children: [
      { title: 'Saldos', path: '/inventory/balances', permission: 'stock.read' },
      { title: 'Movimentações', path: '/inventory/movements', permission: 'stock.read' },
      { title: 'Ajustes', path: '/inventory/adjustments', permission: 'stock.adjust' },
      { title: 'Transferências', path: '/inventory/transfers', permission: 'stock.transfer' },
      { title: 'Inventários', path: '/inventory/counts', permission: 'stock.inventory' },
    ],
  },
  {
    title: 'Compras',
    icon: ShoppingBag,
    rootPath: '/purchasing',
    children: [
      { title: 'Pedidos de compra', path: '/purchasing/orders', permission: 'purchase_orders.read' },
      { title: 'Recebimentos', path: '/purchasing/receipts', permission: 'purchase_receipts.read' },
    ],
  },
  {
    title: 'Financeiro',
    icon: Wallet,
    rootPath: '/finance',
    children: [
      { title: 'Contas a receber', path: '/finance/receivables', permission: 'financial_titles.read' },
      { title: 'Contas a pagar', path: '/finance/payables', permission: 'financial_titles.read' },
      { title: 'Contas e extratos', path: '/finance/accounts', permission: 'financial_accounts.read' },
      { title: 'Caixa', path: '/finance/cash-sessions', permission: ['cash_sessions.open', 'cash_sessions.read_all'] },
      { title: 'Transferências', path: '/finance/transfers', permission: 'financial_transfers.read' },
    ],
  },
  {
    title: 'Cadastros',
    icon: Users,
    rootPath: '/registry',
    children: [
      { title: 'Clientes e fornecedores', path: '/registry/partners', permission: 'partners.read' },
      { title: 'Produtos e serviços', path: '/registry/products', permission: 'products.read' },
      { title: 'Categorias', path: '/registry/categories', permission: 'categories.read' },
    ],
  },
  { title: 'Relatórios', icon: BarChart3, path: '/reports', permission: REPORTS },
  {
    title: 'Administração',
    icon: ExternalLink,
    path: generalSettings.adminUrl,
    external: true,
    adminOnly: true,
  },
];

/** The modules of the switcher in the sidebar header (06 §6): the first page of each one. */
export const MENU_ROOT: MenuConfig = [
  { title: 'Dashboard', icon: LayoutDashboard, path: '/', rootPath: '/', permission: 'dashboard.read' },
  { title: 'Vendas', icon: ShoppingCart, path: '/sales/orders', rootPath: '/sales', permission: 'sales.read' },
  { title: 'Ordens de serviço', icon: Wrench, path: '/service-orders/board', rootPath: '/service-orders', permission: 'service_orders.read' },
  { title: 'Estoque', icon: Boxes, path: '/inventory/balances', rootPath: '/inventory', permission: 'stock.read' },
  { title: 'Compras', icon: ShoppingBag, path: '/purchasing/orders', rootPath: '/purchasing', permission: 'purchase_orders.read' },
  { title: 'Financeiro', icon: Wallet, path: '/finance/receivables', rootPath: '/finance', permission: 'financial_titles.read' },
  { title: 'Cadastros', icon: ClipboardList, path: '/registry/partners', rootPath: '/registry', permission: 'partners.read' },
];

export interface MenuAccess {
  can: (permission: string | undefined) => boolean;
  isAdmin: boolean;
}

export function allowed(item: MenuItem, access: MenuAccess): boolean {
  if (item.adminOnly && !access.isAdmin) return false;
  if (Array.isArray(item.permission)) return item.permission.some(access.can);
  return access.can(item.permission);
}

/** The menu without the items the user cannot open, nor the groups left empty. */
export function filterMenu(menu: MenuConfig, access: MenuAccess): MenuConfig {
  return menu.flatMap((item) => {
    if (!allowed(item, access)) return [];
    if (!item.children) return [item];
    const children = filterMenu(item.children, access);
    return children.length ? [{ ...item, children }] : [];
  });
}

/** Every page of the menu, for the global search (title and the group it is in). */
export function menuPages(menu: MenuConfig, group?: string): { title: string; path: string; group?: string }[] {
  return menu.flatMap((item) => {
    if (item.children) return menuPages(item.children, item.title);
    return item.path && !item.external ? [{ title: item.title ?? '', path: item.path, group }] : [];
  });
}
