import type { ComponentProps } from 'react';
import { Link } from 'react-router-dom';
import { useAuth } from '@/auth/auth-context';
import { generalSettings } from '@/config/general.config';
import { toAbsoluteUrl } from '@/lib/helpers';
import { useScrolling } from '@/hooks/use-scrolling';
import { Sidebar, SidebarContent, SidebarFooter, SidebarHeader, SidebarMenu, SidebarMenuButton, SidebarMenuItem } from '@/components/ui/sidebar';
import { useErpMenu } from '../use-erp-menu';
import { NavMain } from './nav-main';
import { NavSecondary } from './nav-secondary';
import { NavUser } from './nav-user';

/** The sidebar of the app (the app-sidebar of the dashboard example of shadcn/ui). */
export function AppSidebar(props: ComponentProps<typeof Sidebar>) {
  const { company } = useAuth();
  const { sidebar } = useErpMenu();
  const scrolling = useScrolling();
  return (
    <Sidebar collapsible="offcanvas" {...props}>
      <SidebarHeader>
        <SidebarMenu>
          <SidebarMenuItem>
            <SidebarMenuButton asChild className="data-[slot=sidebar-menu-button]:p-1.5!">
              <Link to="/" aria-label={generalSettings.appName}>
                <img src={toAbsoluteUrl('/media/app/decisao-mark.svg')} className="size-5" alt="" />
                <span className="truncate text-base font-semibold">{company?.tradeName ?? generalSettings.appName}</span>
              </Link>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarHeader>
      <SidebarContent className="scrollbar-on-scroll" {...scrolling}>
        <NavMain items={sidebar} />
        <NavSecondary className="mt-auto" />
      </SidebarContent>
      <SidebarFooter>
        <NavUser />
      </SidebarFooter>
    </Sidebar>
  );
}
