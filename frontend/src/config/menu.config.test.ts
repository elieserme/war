import { describe, expect, it } from 'vitest';
import { activeTrail } from '@/layouts/demo6/use-active-menu';
import { filterMenu, MENU_SIDEBAR, menuPages } from './menu.config';

const access = (permissions: string[], isAdmin = false) => ({
  can: (permission: string | undefined) => !permission || permissions.includes('*') || permissions.includes(permission),
  isAdmin,
});

const SELLER = ['dashboard.read', 'sales.read', 'sales.create', 'partners.read', 'products.read', 'cash_sessions.open', 'reports.sales'];

describe('menu', () => {
  it('shows only what a seller can open', () => {
    const menu = filterMenu(MENU_SIDEBAR, access(SELLER));
    expect(menu.map((item) => item.title)).toEqual(['Dashboard', 'Vendas', 'Financeiro', 'Cadastros', 'Relatórios']);
    expect(menu.find((item) => item.title === 'Financeiro')?.children?.map((item) => item.title)).toEqual(['Caixa']);
  });
  it('drops the admin link for non admins and every item without permissions', () => {
    expect(filterMenu(MENU_SIDEBAR, access(['*'])).some((item) => item.title === 'Administração')).toBe(false);
    expect(filterMenu(MENU_SIDEBAR, access(['*'], true)).some((item) => item.title === 'Administração')).toBe(true);
    expect(filterMenu(MENU_SIDEBAR, access([]))).toEqual([]);
  });
  it('finds the active item by the longest path', () => {
    const titles = (path: string) => activeTrail(MENU_SIDEBAR, path).map((item) => item.title);
    expect(titles('/service-orders/new')).toEqual(['Ordens de serviço', 'Nova OS']);
    expect(titles('/service-orders/42')).toEqual(['Ordens de serviço', 'Lista']);
    expect(titles('/')).toEqual(['Dashboard']);
    expect(titles('/nothing')).toEqual([]);
  });
  it('lists the pages for the search, without external links', () => {
    const pages = menuPages(MENU_SIDEBAR);
    expect(pages.find((page) => page.path === '/registry/partners')?.group).toBe('Cadastros');
    expect(pages.some((page) => page.title === 'Administração')).toBe(false);
  });
});
