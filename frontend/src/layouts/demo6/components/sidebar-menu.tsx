import { useCallback } from 'react';
import { ExternalLink } from 'lucide-react';
import { Link, useLocation } from 'react-router-dom';
import type { MenuConfig, MenuItem } from '@/config/types';
import {
  AccordionMenu,
  AccordionMenuClassNames,
  AccordionMenuGroup,
  AccordionMenuItem,
  AccordionMenuSub,
  AccordionMenuSubContent,
  AccordionMenuSubTrigger,
} from '@/components/ui/accordion-menu';
import { useActiveTrail } from '../use-active-menu';
import { useErpMenu } from '../use-erp-menu';

const classNames: AccordionMenuClassNames = {
  root: 'space-y-2.5 px-3.5',
  group: 'gap-px',
  label: 'uppercase text-xs font-medium text-muted-foreground/70 pt-2.25 pb-px',
  separator: '',
  item: 'h-9 hover:bg-transparent border border-transparent text-accent-foreground hover:text-mono data-[selected=true]:text-mono data-[selected=true]:bg-background data-[selected=true]:border-border data-[selected=true]:font-medium',
  sub: '',
  subTrigger:
    'h-9 hover:bg-transparent border border-transparent text-accent-foreground hover:text-mono data-[selected=true]:text-mono data-[selected=true]:bg-background data-[selected=true]:border-border data-[selected=true]:font-medium',
  subContent: 'py-0',
  indicator: '',
};

/** The menu of the ERP, filtered by permission (template: layout 6 sidebar-menu-primary). */
export function SidebarMenu() {
  const { pathname } = useLocation();
  const { sidebar } = useErpMenu();
  const trail = useActiveTrail(sidebar);
  const active = trail.at(-1)?.path ?? pathname;
  // Only the item of the trail is selected (the longest path), not every prefix of it
  const matchPath = useCallback((path: string) => path === active, [active]);

  const leaf = (item: MenuItem, top: boolean) => (
    <AccordionMenuItem key={item.path} value={item.path ?? ''} className={top ? 'text-sm font-medium' : 'text-[13px]'}>
      {item.external ? (
        <a href={item.path} target="_blank" rel="noreferrer">
          {top && item.icon && <item.icon data-slot="accordion-menu-icon" />}
          <span data-slot="accordion-menu-title">{item.title}</span>
          <ExternalLink className="ms-auto size-3.5! text-muted-foreground" />
        </a>
      ) : (
        <Link to={item.path ?? '/'}>
          {top && item.icon && <item.icon data-slot="accordion-menu-icon" />}
          <span data-slot="accordion-menu-title">{item.title}</span>
        </Link>
      )}
    </AccordionMenuItem>
  );

  const build = (items: MenuConfig) =>
    items.map((item, index) =>
      item.children ? (
        <AccordionMenuSub key={item.rootPath ?? index} value={item.rootPath ?? `root-${index}`}>
          <AccordionMenuSubTrigger className="text-sm font-medium">
            {item.icon && <item.icon data-slot="accordion-menu-icon" />}
            <span data-slot="accordion-menu-title">{item.title}</span>
          </AccordionMenuSubTrigger>
          <AccordionMenuSubContent type="single" collapsible parentValue={item.rootPath ?? `root-${index}`} className="ps-6">
            <AccordionMenuGroup>{item.children.map((child) => leaf(child, false))}</AccordionMenuGroup>
          </AccordionMenuSubContent>
        </AccordionMenuSub>
      ) : (
        leaf(item, true)
      ),
    );

  return (
    <nav aria-label="Menu" className="kt-scrollable-y-auto grow max-h-[calc(100vh-11.5rem)]">
      <AccordionMenu type="single" selectedValue={active} matchPath={matchPath} collapsible classNames={classNames}>
        {build(sidebar)}
      </AccordionMenu>
    </nav>
  );
}
