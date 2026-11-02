import { Fragment, ReactNode } from 'react';
import { Helmet } from 'react-helmet-async';
import { Link } from 'react-router-dom';
import { generalSettings } from '@/config/general.config';
import { cn } from '@/lib/utils';
import { useActiveTrail } from '../use-active-menu';
import { useErpMenu } from '../use-erp-menu';
import { StoreSwitcher } from './store-switcher';

/** The head of a page: title, breadcrumb and actions (template: layout 6 toolbar). */
export function Toolbar({ children }: { children?: ReactNode }) {
  return <div className="flex flex-wrap items-center justify-between gap-3 pb-5">{children}</div>;
}

export function ToolbarActions({ children }: { children?: ReactNode }) {
  return <div className="flex flex-wrap items-center gap-1.5 lg:gap-3.5">{children}</div>;
}

export function ToolbarBreadcrumbs() {
  const { sidebar } = useErpMenu();
  const trail = useActiveTrail(sidebar);
  if (trail.length < 2) return null;
  return (
    <nav aria-label="Breadcrumb" className="flex items-center gap-1 text-sm">
      {trail.map((item, index) => {
        const last = index === trail.length - 1;
        return (
          <Fragment key={item.path ?? item.title}>
            {item.path && !last ? (
              <Link to={item.path} className="text-secondary-foreground hover:text-primary">
                {item.title}
              </Link>
            ) : (
              <span className={cn(last ? 'text-mono' : 'text-secondary-foreground')} aria-current={last ? 'page' : undefined}>
                {item.title}
              </span>
            )}
            {!last && <span className="text-muted-foreground">/</span>}
          </Fragment>
        );
      })}
    </nav>
  );
}

export function ToolbarHeading({ title, description }: { title?: ReactNode; description?: ReactNode }) {
  const { sidebar } = useErpMenu();
  const item = useActiveTrail(sidebar).at(-1);
  const heading = title ?? item?.title;
  return (
    <div className="flex flex-col gap-1">
      <Helmet>
        <title>{typeof heading === 'string' ? `${heading} · ${generalSettings.appName}` : generalSettings.appName}</title>
      </Helmet>
      <div className="flex flex-col flex-wrap gap-1 md:flex-row md:items-center lg:gap-5">
        <h1 className="text-lg font-medium text-mono">{heading}</h1>
        <ToolbarBreadcrumbs />
      </div>
      {description && <p className="text-sm text-muted-foreground">{description}</p>}
    </div>
  );
}

/** The standard head: the title of the menu, the actions and the store switcher. */
export function PageToolbar({ title, description, actions }: { title?: ReactNode; description?: ReactNode; actions?: ReactNode }) {
  return (
    <Toolbar>
      <ToolbarHeading title={title} description={description} />
      <ToolbarActions>
        {actions}
        <StoreSwitcher />
      </ToolbarActions>
    </Toolbar>
  );
}
