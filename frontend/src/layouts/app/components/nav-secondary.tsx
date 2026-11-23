import type { ComponentProps } from 'react';
import { Bell, Search } from '@/components/icons';
import { useT } from '@/i18n/i18n';
import { Kbd } from '@/components/ui/kbd';
import { SidebarGroup, SidebarGroupContent, SidebarMenu, SidebarMenuBadge, SidebarMenuButton, SidebarMenuItem } from '@/components/ui/sidebar';
import { NotificationsSheet } from './notifications-sheet';
import { useSearch } from './search-dialog';

/** The notices of the day and the global search, at the bottom of the sidebar. */
export function NavSecondary(props: ComponentProps<typeof SidebarGroup>) {
  const t = useT();
  const { open } = useSearch();
  return (
    <SidebarGroup {...props}>
      <SidebarGroupContent>
        <SidebarMenu>
          <SidebarMenuItem>
            <NotificationsSheet
              trigger={(count) => (
                <SidebarMenuButton tooltip={t('layout.notices.title')}>
                  <Bell />
                  <span>{t('layout.notices.title')}</span>
                  {count > 0 && <SidebarMenuBadge className="rounded-full bg-destructive text-white peer-hover/menu-button:text-white">{count}</SidebarMenuBadge>}
                </SidebarMenuButton>
              )}
            />
          </SidebarMenuItem>
          <SidebarMenuItem>
            <SidebarMenuButton tooltip={t('layout.search')} onClick={open}>
              <Search />
              <span>{t('layout.search')}</span>
              <Kbd className="ms-auto">Ctrl K</Kbd>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarGroupContent>
    </SidebarGroup>
  );
}
