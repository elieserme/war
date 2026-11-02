import { useEffect, useState } from 'react';
import { Menu } from 'lucide-react';
import { Link, useLocation } from 'react-router-dom';
import { generalSettings } from '@/config/general.config';
import { useT } from '@/i18n/i18n';
import { toAbsoluteUrl } from '@/lib/helpers';
import { Button } from '@/components/ui/button';
import { Sheet, SheetBody, SheetContent, SheetHeader, SheetTitle, SheetTrigger } from '@/components/ui/sheet';
import { SidebarFooter } from './sidebar';
import { SidebarHeader } from './sidebar-header';
import { SidebarMenu } from './sidebar-menu';

/** The header of small screens: the logo and the sidebar in a sheet (template: layout 6 header). */
export function Header() {
  const t = useT();
  const { pathname } = useLocation();
  const [open, setOpen] = useState(false);

  // A page chosen in the menu closes it
  useEffect(() => setOpen(false), [pathname]);

  return (
    <header className="fixed start-0 end-0 top-0 z-10 flex h-(--header-height) shrink-0 items-center bg-muted lg:hidden">
      <div className="container flex flex-wrap items-center justify-between gap-3">
        <Link to="/" aria-label={generalSettings.appName}>
          <img src={toAbsoluteUrl('/media/app/decisao-logo-light.svg')} className="h-[30px] dark:hidden" alt="" />
          <img src={toAbsoluteUrl('/media/app/decisao-logo-dark.svg')} className="hidden h-[30px] dark:block" alt="" />
        </Link>
        <Sheet open={open} onOpenChange={setOpen}>
          <SheetTrigger asChild>
            <Button variant="ghost" mode="icon" aria-label={t('layout.openMenu')}>
              <Menu />
            </Button>
          </SheetTrigger>
          <SheetContent className="w-[275px] gap-0 p-0" side="left" close={false}>
            <SheetHeader className="space-y-0 p-0">
              <SheetTitle className="sr-only">{t('layout.openMenu')}</SheetTitle>
            </SheetHeader>
            <SheetBody className="flex grow flex-col p-0">
              <SidebarHeader />
              <SidebarMenu />
              <SidebarFooter />
            </SheetBody>
          </SheetContent>
        </Sheet>
      </div>
    </header>
  );
}
