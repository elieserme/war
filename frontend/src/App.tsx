import { AuthProvider } from '@/auth/auth-context';
import { I18nProvider } from '@/i18n/i18n';
import { ErrorBoundary } from '@/pages/errors/error-pages';
import { AppRouting } from '@/routing/app-routing';
import { ThemeProvider } from 'next-themes';
import { createBrowserRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { LoadingBarContainer } from 'react-top-loading-bar';
import { QueryProvider } from '@/providers/query-provider';
import { Toaster } from '@/components/ui/sonner';
import { ThemeToggle } from '@/components/erp/theme-toggle';

const { BASE_URL } = import.meta.env;

/** The key of the theme: the same in index.html, which applies it before React loads. */
export const THEME_KEY = 'decisao-theme';

// A data router (useBlocker: the forms with changes not saved ask before they are left); its one
// route renders the <Routes> of AppRouting, as the BrowserRouter did
const router = createBrowserRouter(
  [
    {
      path: '*',
      element: (
        <>
          <Toaster richColors position="top-right" />
          <AppRouting />
          <ThemeToggle />
        </>
      ),
    },
  ],
  { basename: BASE_URL },
);

export function App() {
  return (
    <ThemeProvider
      attribute="class"
      defaultTheme="system"
      storageKey={THEME_KEY}
      enableSystem
      disableTransitionOnChange
      enableColorScheme
    >
      <I18nProvider>
        <ErrorBoundary>
          <QueryProvider>
            <AuthProvider>
              <LoadingBarContainer>
                <RouterProvider router={router} />
              </LoadingBarContainer>
            </AuthProvider>
          </QueryProvider>
        </ErrorBoundary>
      </I18nProvider>
    </ThemeProvider>
  );
}
