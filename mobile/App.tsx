import 'react-native-gesture-handler';
import React, {useEffect} from 'react';
import AsyncStorage from '@react-native-async-storage/async-storage';
import {QueryClient, QueryClientProvider} from '@tanstack/react-query';

import {DataProvider} from './src/hooks';
import {AuthProvider} from './src/hooks/useAuth';
import {StoreProvider} from './src/hooks/useStore';
import {CartProvider} from './src/hooks/useCart';
import {PhotoQueueProvider} from './src/hooks/usePhotoQueue';
import {SyncProvider} from './src/hooks/useSync';
import AppNavigation from './src/navigation/App';

// The data of the API (07 §3); offline reads come from the encrypted SQLCipher mirror, never
// from plaintext AsyncStorage persistence (which would expose PII, costs, and device passwords).
const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: (count, error) => count < 2 && !((error as {status?: number})?.status ?? 0).toString().startsWith('4'),
      staleTime: 30_000,
      gcTime: 10 * 60 * 1000,
    },
  },
});

const LEGACY_QUERY_CACHE_KEY = 'decisao.queries';

export default function App() {
  useEffect(() => {
    // Purge any legacy plaintext TanStack Query cache left from earlier versions.
    AsyncStorage.removeItem(LEGACY_QUERY_CACHE_KEY).catch(() => undefined);
  }, []);

  return (
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <SyncProvider>
          <StoreProvider>
            <CartProvider>
              <PhotoQueueProvider>
                <DataProvider>
                  <AppNavigation />
                </DataProvider>
              </PhotoQueueProvider>
            </CartProvider>
          </StoreProvider>
        </SyncProvider>
      </AuthProvider>
    </QueryClientProvider>
  );
}
