import { describe, expect, it } from 'vitest';
import { activeTrail } from '@/layouts/app/use-active-menu';
import { filterMenu, MENU_SIDEBAR, menuPages } from './menu.config';

const access = (permissions: string[], isAdmin = false) => ({
  can: (permission: string | undefined) => !permission || permissions.includes('*') || permissions.includes(permission),
  isAdmin,
});

const SELLER = ['dashboard.read', 'sales.read', 'sales.create', 'partners.read', 'products.read', 'cash_sessions.open', 'reports.sales'];

describe('menu', () => {
  it('shows only what a seller can open', () => {
    const menu = filterMenu(MENU_SIDEBAR, access(SELLER));
    expect(menu.map((item) => item.title)).toEqual(['Dashboard', 'Vendas', 'Financeiro', 'Cadastros', 'Relatórios', 'Suporte']);
    expect(menu.find((item) => item.title === 'Financeiro')?.children?.map((item) => item.title)).toEqual(['Caixa']);
  });
  it('shows the questionnaire in the settings to who registers it, not to who only answers it', () => {
    const settings = (permissions: string[]) =>
      filterMenu(MENU_SIDEBAR, access(permissions))
        .find((item) => item.title === 'Configurações')
        ?.children?.map((item) => item.title);
    expect(settings(['service_order_questions.update'])).toEqual(['Questionário da OS']);
    expect(settings(['service_orders.create', 'service_order_questions.read'])).toBeUndefined();
    expect(activeTrail(MENU_SIDEBAR, '/settings/service-order-questions/trash').map((item) => item.title)).toEqual([
      'Configurações',
      'Questionário da OS',
    ]);
  });
  it('drops every item without permissions but the support, open to every member', () => {
    expect(filterMenu(MENU_SIDEBAR, access([])).map((item) => item.title)).toEqual(['Suporte']);
  });
  it('finds the active item by the longest path', () => {
    const titles = (path: string) => activeTrail(MENU_SIDEBAR, path).map((item) => item.title);
    expect(titles('/service-orders/new')).toEqual(['Ordens de serviço', 'Nova OS']);
    expect(titles('/service-orders/42')).toEqual(['Ordens de serviço', 'Lista']);
    expect(titles('/')).toEqual(['Dashboard']);
    expect(titles('/nothing')).toEqual([]);
  });
  it('lists the pages for the search', () => {
    const pages = menuPages(MENU_SIDEBAR);
    expect(pages.find((page) => page.path === '/registry/partners')?.group).toBe('Cadastros');
  });
});
