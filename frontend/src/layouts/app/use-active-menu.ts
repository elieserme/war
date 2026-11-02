import { useMemo } from 'react';
import { useLocation } from 'react-router-dom';
import type { MenuConfig, MenuItem } from '@/config/types';

/** Whether path is the page or one of its subpages (/sales/orders matches /sales/orders/42). */
export function matches(path: string | undefined, pathname: string): boolean {
  if (!path) return false;
  if (path === '/') return pathname === '/';
  return pathname === path || pathname.startsWith(`${path}/`);
}

/**
 * The item of the menu for the page, and its breadcrumb: the longest path that matches, so
 * /service-orders/new is "Nova OS", not "Lista" (/service-orders).
 */
export function activeTrail(menu: MenuConfig, pathname: string): MenuItem[] {
  let best: MenuItem[] = [];
  const walk = (items: MenuConfig, trail: MenuItem[]) => {
    for (const item of items) {
      const here = [...trail, item];
      if (!item.external && matches(item.path, pathname) && (item.path?.length ?? 0) > (best.at(-1)?.path?.length ?? -1)) {
        best = here;
      }
      if (item.children) walk(item.children, here);
    }
  };
  walk(menu, []);
  return best;
}

export function useActiveTrail(menu: MenuConfig): MenuItem[] {
  const { pathname } = useLocation();
  return useMemo(() => activeTrail(menu, pathname), [menu, pathname]);
}
