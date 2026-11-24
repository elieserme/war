import 'react-native-gesture-handler';
import React from 'react';
import AsyncStorage from '@react-native-async-storage/async-storage';
import {QueryClient} from '@tanstack/react-query';
import {createAsyncStoragePersister} from '@tanstack/query-async-storage-persister';
import {PersistQueryClientProvider} from '@tanstack/react-query-persist-client';

import {DataProvider} from './src/hooks';
import {AuthProvider} from './src/hooks/useAuth';
import {StoreProvider} from './src/hooks/useStore';
import {CartProvider} from './src/hooks/useCart';
import {PhotoQueueProvider} from './src/hooks/usePhotoQueue';
import {SyncProvider} from './src/hooks/useSync';
import AppNavigation from './src/navigation/App';

// The data of the API (07 §3); a 4xx is not retried, the screens show it
const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: (count, error) => count < 2 && !((error as {status?: number})?.status ?? 0).toString().startsWith('4'),
      staleTime: 30_000,
      // A query kept on the device lives as long as its copy
      gcTime: 7 * 24 * 60 * 60 * 1000,
    },
  },
});

// The queries marked persist (the product detail, 07 §8.4) are kept on the device for a week, so a
// product already seen opens offline; signing out clears the cache, and with it this copy
const persister = createAsyncStoragePersister({storage: AsyncStorage, key: 'decisao.queries'});
const persistOptions = {
  persister,
  maxAge: 7 * 24 * 60 * 60 * 1000,
  dehydrateOptions: {shouldDehydrateQuery: (query: {meta?: Record<string, unknown>; state: {status: string}}) => query.meta?.persist === true && query.state.status === 'success'},
};

export default function App() {
  return (
    <PersistQueryClientProvider client={queryClient} persistOptions={persistOptions}>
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
    </PersistQueryClientProvider>
  );
}
