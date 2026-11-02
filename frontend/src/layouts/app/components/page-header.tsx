import type { ReactNode } from 'react';
import { generalSettings } from '@/config/general.config';
import { useActiveTrail } from '../use-active-menu';
import { useErpMenu } from '../use-erp-menu';

/**
 * The head of a page: the title (the item of the menu by default), a description and the
 * actions. The breadcrumb and the store are in the header of the layout.
 */
export function PageToolbar({ title, description, actions }: { title?: ReactNode; description?: ReactNode; actions?: ReactNode }) {
  const { sidebar } = useErpMenu();
  const item = useActiveTrail(sidebar).at(-1);
  const heading = title ?? item?.title;
  return (
    <div className="mb-4 flex flex-wrap items-center justify-between gap-3 md:mb-6">
      <title>{typeof heading === 'string' ? `${heading} · ${generalSettings.appName}` : generalSettings.appName}</title>
      <div className="flex min-w-0 flex-col gap-1">
        <h1 className="text-2xl font-semibold tracking-tight">{heading}</h1>
        {description && <p className="text-sm text-muted-foreground">{description}</p>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  );
}
