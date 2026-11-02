import { Fragment } from 'react';
import { Link } from 'react-router-dom';
import { Breadcrumb, BreadcrumbItem, BreadcrumbLink, BreadcrumbList, BreadcrumbPage, BreadcrumbSeparator } from '@/components/ui/breadcrumb';
import { Separator } from '@/components/ui/separator';
import { SidebarTrigger } from '@/components/ui/sidebar';
import { useActiveTrail } from '../use-active-menu';
import { useErpMenu } from '../use-erp-menu';
import { StoreSwitcher } from './store-switcher';

/** Where the page is in the menu (the trail of the active item). */
function PageBreadcrumb() {
  const { sidebar } = useErpMenu();
  const trail = useActiveTrail(sidebar);
  if (trail.length === 0) return null;
  return (
    <Breadcrumb className="min-w-0">
      <BreadcrumbList className="flex-nowrap">
        {trail.map((item, index) => {
          const last = index === trail.length - 1;
          return (
            <Fragment key={item.path ?? item.rootPath ?? item.title}>
              <BreadcrumbItem className={last ? 'min-w-0' : 'hidden md:inline-flex'}>
                {last || !item.path ? (
                  last ? <BreadcrumbPage className="truncate font-medium">{item.title}</BreadcrumbPage> : <span>{item.title}</span>
                ) : (
                  <BreadcrumbLink asChild>
                    <Link to={item.path}>{item.title}</Link>
                  </BreadcrumbLink>
                )}
              </BreadcrumbItem>
              {!last && <BreadcrumbSeparator className="hidden md:block" />}
            </Fragment>
          );
        })}
      </BreadcrumbList>
    </Breadcrumb>
  );
}

/** The header of the page (the site-header of the dashboard example of shadcn/ui). */
export function SiteHeader() {
  return (
    <header className="flex h-(--header-height) shrink-0 items-center gap-2 border-b transition-[width,height] ease-linear group-has-data-[collapsible=icon]/sidebar-wrapper:h-(--header-height)">
      <div className="flex w-full min-w-0 items-center gap-1 px-4 lg:gap-2 lg:px-6">
        <SidebarTrigger className="-ms-1" />
        <Separator orientation="vertical" className="mx-2 data-[orientation=vertical]:h-4" />
        <PageBreadcrumb />
        <div className="ms-auto flex items-center gap-2">
          <StoreSwitcher />
        </div>
      </div>
    </header>
  );
}
