import { type ReactNode, useState } from 'react';
import { ChevronRight, CirclePlus, ExternalLink, MonitorSmartphone } from '@/components/icons';
import { Link } from 'react-router-dom';
import { useAuth } from '@/auth/auth-context';
import type { MenuConfig, MenuItem } from '@/config/types';
import { Button } from '@/components/ui/button';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible';
import {
  SidebarGroup,
  SidebarGroupContent,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarMenuSub,
  SidebarMenuSubButton,
  SidebarMenuSubItem,
  useSidebar,
} from '@/components/ui/sidebar';
import { useActiveTrail } from '../use-active-menu';

/** The quick actions above the menu (the "Quick Create" of the example): a new sale and the POS. */
function QuickActions() {
  const { can } = useAuth();
  const { isMobile, setOpenMobile } = useSidebar();
  if (!can('sales.create')) return null;
  const close = () => isMobile && setOpenMobile(false);
  return (
    <SidebarMenu>
      <SidebarMenuItem className="flex items-center gap-2">
        <SidebarMenuButton
          asChild
          tooltip="Nova venda"
          className="min-w-8 bg-primary text-primary-foreground duration-200 ease-linear hover:bg-primary/90 hover:text-primary-foreground active:bg-primary/90 active:text-primary-foreground"
        >
          <Link to="/sales/new" onClick={close}>
            <CirclePlus />
            <span>Nova venda</span>
          </Link>
        </SidebarMenuButton>
        <Button asChild size="icon" variant="outline" className="size-8 group-data-[collapsible=icon]:opacity-0">
          <Link to="/pos" onClick={close} aria-label="PDV" title="PDV">
            <MonitorSmartphone />
          </Link>
        </Button>
      </SidebarMenuItem>
    </SidebarMenu>
  );
}

/** The menu of the ERP, filtered by permission: the groups open and close (06 §6). */
export function NavMain({ items }: { items: MenuConfig }) {
  const trail = useActiveTrail(items);
  const active = trail.at(-1);
  const { isMobile, setOpenMobile } = useSidebar();
  // A group is open when the user opened it, or when the page is in it
  const [open, setOpen] = useState<Record<string, boolean>>({});
  const close = () => isMobile && setOpenMobile(false);

  const link = (item: MenuItem, content: ReactNode) =>
    item.external ? (
      <a href={item.path} target="_blank" rel="noreferrer">
        {content}
        <ExternalLink className="ms-auto size-3.5 text-muted-foreground" />
      </a>
    ) : (
      <Link to={item.path ?? '/'} onClick={close}>
        {content}
      </Link>
    );

  return (
    <SidebarGroup>
      <SidebarGroupContent className="flex flex-col gap-2">
        <QuickActions />
        <nav aria-label="Menu">
          <SidebarMenu>
            {items.map((item, index) => {
              if (!item.children) {
                return (
                  <SidebarMenuItem key={item.path}>
                    <SidebarMenuButton asChild tooltip={item.title} isActive={item === active}>
                      {link(
                        item,
                        <>
                          {item.icon && <item.icon />}
                          <span>{item.title}</span>
                        </>,
                      )}
                    </SidebarMenuButton>
                  </SidebarMenuItem>
                );
              }
              const key = item.rootPath ?? `group-${index}`;
              const isOpen = open[key] ?? trail.includes(item);
              return (
                <Collapsible key={key} asChild open={isOpen} onOpenChange={(value) => setOpen((state) => ({ ...state, [key]: value }))} className="group/collapsible">
                  <SidebarMenuItem>
                    <CollapsibleTrigger asChild>
                      {/* The group of the page shows it even closed */}
                      <SidebarMenuButton
                        tooltip={item.title}
                        className={trail.includes(item) ? 'font-medium text-sidebar-primary hover:text-sidebar-primary data-[state=open]:hover:text-sidebar-primary' : undefined}
                      >
                        {item.icon && <item.icon />}
                        <span>{item.title}</span>
                        <ChevronRight className="ms-auto transition-transform duration-200 group-data-[state=open]/collapsible:rotate-90" />
                      </SidebarMenuButton>
                    </CollapsibleTrigger>
                    <CollapsibleContent>
                      <SidebarMenuSub>
                        {item.children.map((child) => (
                          <SidebarMenuSubItem key={child.path}>
                            <SidebarMenuSubButton asChild isActive={child === active}>
                              {link(child, <span>{child.title}</span>)}
                            </SidebarMenuSubButton>
                          </SidebarMenuSubItem>
                        ))}
                      </SidebarMenuSub>
                    </CollapsibleContent>
                  </SidebarMenuItem>
                </Collapsible>
              );
            })}
          </SidebarMenu>
        </nav>
      </SidebarGroupContent>
    </SidebarGroup>
  );
}
