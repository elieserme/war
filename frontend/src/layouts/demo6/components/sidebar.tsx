import { Bell } from 'lucide-react';
import { useAuth } from '@/auth/auth-context';
import { useT } from '@/i18n/i18n';
import { Button } from '@/components/ui/button';
import { UserAvatar } from '@/components/erp/user-avatar';
import { NotificationsSheet } from './notifications-sheet';
import { SidebarHeader } from './sidebar-header';
import { SidebarMenu } from './sidebar-menu';
import { UserDropdownMenu } from './user-dropdown-menu';

/** The user and the notifications at the bottom of the sidebar (template: sidebar-footer). */
export function SidebarFooter() {
  const t = useT();
  const { user } = useAuth();
  return (
    <div className="flex h-14 shrink-0 items-center justify-between ps-4 pe-3.5">
      <UserDropdownMenu
        trigger={
          <button type="button" className="flex min-w-0 items-center gap-2 rounded-full text-start focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none" aria-label={t('layout.user.menu')}>
            <UserAvatar user={user} className="border-2 border-secondary" />
            <span className="hidden min-w-0 xl:block">
              <span className="block max-w-[140px] truncate text-sm font-medium text-mono">{user?.name}</span>
            </span>
          </button>
        }
      />
      <NotificationsSheet
        trigger={(count) => (
          <Button variant="ghost" mode="icon" className="relative hover:bg-background hover:[&_svg]:text-primary" aria-label={t('layout.notices.title')}>
            <Bell className="size-4.5!" />
            {count > 0 && (
              <span className="absolute end-1 top-1 flex size-4 items-center justify-center rounded-full bg-red-500 text-[10px] font-semibold text-white">
                {count}
              </span>
            )}
          </Button>
        )}
      />
    </div>
  );
}

export function Sidebar() {
  return (
    <aside className="fixed top-0 bottom-0 z-20 flex w-(--sidebar-width) shrink-0 flex-col bg-(--page-bg) dark:bg-(--page-bg-dark)">
      <SidebarHeader />
      <SidebarMenu />
      <SidebarFooter />
    </aside>
  );
}
