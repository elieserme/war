import { ThemeProvider } from 'next-themes';
import { HelmetProvider } from 'react-helmet-async';
import { BrowserRouter } from 'react-router-dom';
import { LoadingBarContainer } from 'react-top-loading-bar';
import { AuthProvider } from '@/auth/auth-context';
import { I18nProvider } from '@/i18n/i18n';
import { ErrorBoundary } from '@/pages/errors/error-pages';
import { QueryProvider } from '@/providers/query-provider';
import { AppRouting } from '@/routing/app-routing';
import { Toaster } from '@/components/ui/sonner';

const { BASE_URL } = import.meta.env;

/** The key of the theme: the same in index.html, which applies it before React loads. */
export const THEME_KEY = 'decisao-theme';

export function App() {
  return (
    <ThemeProvider attribute="class" defaultTheme="system" storageKey={THEME_KEY} enableSystem disableTransitionOnChange enableColorScheme>
      <I18nProvider>
        <ErrorBoundary>
          <HelmetProvider>
            <QueryProvider>
              <AuthProvider>
                <LoadingBarContainer>
                  <BrowserRouter basename={BASE_URL}>
                    <Toaster richColors position="top-right" />
                    <AppRouting />
                  </BrowserRouter>
                </LoadingBarContainer>
              </AuthProvider>
            </QueryProvider>
          </HelmetProvider>
        </ErrorBoundary>
      </I18nProvider>
    </ThemeProvider>
  );
}
