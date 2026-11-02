import { ChevronDown, Search } from 'lucide-react';
import { Link, useLocation } from 'react-router-dom';
import { useAuth } from '@/auth/auth-context';
import { generalSettings } from '@/config/general.config';
import { useT } from '@/i18n/i18n';
import { toAbsoluteUrl } from '@/lib/helpers';
import { cn } from '@/lib/utils';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Kbd } from '@/components/ui/kbd';
import { matches } from '../use-active-menu';
import { useErpMenu } from '../use-erp-menu';
import { useSearch } from './search-dialog';

/** The logo, the module switcher (MENU_ROOT) and the global search (template: sidebar-header). */
export function SidebarHeader() {
  const t = useT();
  const { company } = useAuth();
  const { root } = useErpMenu();
  const { pathname } = useLocation();
  // The module of the page: the longest rootPath that contains it
  const current = root
    .filter((item) => matches(item.rootPath, pathname))
    .sort((a, b) => (b.rootPath?.length ?? 0) - (a.rootPath?.length ?? 0))[0];
  const { open } = useSearch();

  return (
    <div className="mb-3.5">
      <div className="flex h-[70px] items-center justify-between gap-2.5 px-3.5">
        <Link to="/" aria-label={generalSettings.appName} className="shrink-0">
          <img src={toAbsoluteUrl('/media/app/decisao-mark.svg')} className="h-[42px]" alt="" />
        </Link>

        <DropdownMenu>
          <DropdownMenuTrigger className="flex w-[170px] cursor-pointer items-center justify-between gap-2 text-start font-medium text-mono">
            <span className="min-w-0">
              <span className="block truncate text-sm">{company?.tradeName ?? generalSettings.appName}</span>
              <span className="block truncate text-xs font-normal text-muted-foreground">{current?.title ?? t('layout.modules')}</span>
            </span>
            <ChevronDown className="size-3.5! shrink-0 text-muted-foreground" />
          </DropdownMenuTrigger>
          <DropdownMenuContent sideOffset={10} side="bottom" align="start" className="w-56">
            <DropdownMenuLabel>{t('layout.modules')}</DropdownMenuLabel>
            {root.map((item) => (
              <DropdownMenuItem key={item.path} asChild className={cn(item === current && 'bg-accent')}>
                <Link to={item.path ?? '/'}>
                  {item.icon && <item.icon />}
                  {item.title}
                </Link>
              </DropdownMenuItem>
            ))}
            <DropdownMenuSeparator />
            <DropdownMenuItem asChild>
              <Link to="/auth/select-company">{t('layout.switchCompany')}</Link>
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </div>

      <div className="mb-1 px-3.5 pt-2.5">
        <button
          type="button"
          onClick={open}
          className="relative flex h-8.5 w-full items-center rounded-md border border-input bg-background ps-9 pe-3 text-start text-[0.8125rem] text-muted-foreground shadow-xs shadow-black/5 hover:border-primary focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
        >
          <Search className="absolute start-3 top-1/2 size-4 -translate-y-1/2" />
          {t('layout.search')}
          <Kbd className="ms-auto">Ctrl K</Kbd>
        </button>
      </div>
    </div>
  );
}
