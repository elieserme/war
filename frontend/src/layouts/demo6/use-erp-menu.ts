import { useMemo } from 'react';
import { filterMenu, MENU_ROOT, MENU_SIDEBAR } from '@/config/menu.config';
import { useAuth } from '@/auth/auth-context';

/** The menus of the ERP without what the user cannot open (06 §6). */
export function useErpMenu() {
  const { can, isAdmin, permissions } = useAuth();
  return useMemo(
    () => ({
      sidebar: filterMenu(MENU_SIDEBAR, { can, isAdmin }),
      root: filterMenu(MENU_ROOT, { can, isAdmin }),
    }),
    // can changes with the permissions
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [permissions, isAdmin],
  );
}
