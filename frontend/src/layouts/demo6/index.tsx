/**
 * The layout of the signed-in app (06 §3.1: the demo 6 of Metronic): the sidebar with the
 * menu of the ERP, the header of small screens, and the page in the rounded panel.
 */
import { Helmet } from 'react-helmet-async';
import { Outlet } from 'react-router-dom';
import { generalSettings } from '@/config/general.config';
import { useBodyClass } from '@/hooks/use-body-class';
import { useIsMobile } from '@/hooks/use-mobile';
import { StoreProvider } from '@/providers/store-provider';
import { ConfirmProvider } from '@/components/erp/confirm-dialog';
import { Header } from './components/header';
import { SearchProvider } from './components/search-dialog';
import { Sidebar } from './components/sidebar';

function Footer() {
  return (
    <footer className="footer">
      <div className="container">
        <div className="flex items-center justify-center gap-3 py-5 text-sm text-muted-foreground md:justify-between">
          <span>
            {new Date().getFullYear()} &copy; {generalSettings.appName}
          </span>
          <span className="hidden md:inline">v{generalSettings.appVersion}</span>
        </div>
      </div>
    </footer>
  );
}

export function Demo6Layout() {
  const isMobile = useIsMobile();

  useBodyClass(`
    [--header-height:60px]
    [--sidebar-width:270px]
    lg:overflow-hidden
    bg-muted!
  `);

  return (
    <StoreProvider>
      <SearchProvider>
        <ConfirmProvider>
        <Helmet>
          <title>{generalSettings.appName}</title>
        </Helmet>
        <div className="flex min-w-0 grow">
          {!isMobile && <Sidebar />}
          {isMobile && <Header />}
          <div className="flex min-w-0 grow flex-col pt-(--header-height) lg:flex-row lg:pt-0">
            <div className="m-[15px] mt-0 flex min-w-0 grow flex-col items-stretch rounded-xl border border-input bg-background lg:ms-(--sidebar-width) lg:mt-[15px]">
              <div className="kt-scrollable-y-auto flex grow flex-col pt-5 [--kt-scrollbar-width:auto]">
                <main className="grow" id="content">
                  <Outlet />
                </main>
                <Footer />
              </div>
            </div>
          </div>
        </div>
        </ConfirmProvider>
      </SearchProvider>
    </StoreProvider>
  );
}
