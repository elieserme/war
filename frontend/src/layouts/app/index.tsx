/**
 * The layout of the signed-in app (06 §3.1), the one of the dashboard example of shadcn/ui
 * (https://ui.shadcn.com/examples/dashboard): the inset sidebar with the menu of the ERP, the
 * header with the breadcrumb and the store, and the page.
 */
import type { CSSProperties } from 'react';
import { Suspense } from 'react';
import { Outlet } from 'react-router-dom';
import { StoreProvider } from '@/providers/store-provider';
import { SidebarInset, SidebarProvider } from '@/components/ui/sidebar';
import { ConfirmProvider } from '@/components/erp/confirm-dialog';
import { PageFallback } from '@/components/erp/page-fallback';
import { SubscriptionBanner } from '@/components/erp/subscription-banner';
import { AppSidebar } from './components/app-sidebar';
import { SearchProvider } from './components/search-dialog';
import { SiteHeader } from './components/site-header';

export function AppLayout() {
  return (
    <StoreProvider>
      <SearchProvider>
        <ConfirmProvider>
          <SidebarProvider
            style={
              {
                '--sidebar-width': 'calc(var(--spacing) * 72)',
                '--header-height': 'calc(var(--spacing) * 12)',
              } as CSSProperties
            }
          >
            <AppSidebar variant="inset" />
            <SidebarInset className="min-w-0">
              <SiteHeader />
              <div className="@container/main flex flex-1 flex-col">
                <main
                  id="content"
                  className="flex flex-1 flex-col gap-4 px-4 py-4 md:gap-6 md:py-6 lg:px-6"
                >
                  <SubscriptionBanner />
                  <Suspense fallback={<PageFallback />}>
                    <Outlet />
                  </Suspense>
                </main>
              </div>
            </SidebarInset>
          </SidebarProvider>
        </ConfirmProvider>
      </SearchProvider>
    </StoreProvider>
  );
}
