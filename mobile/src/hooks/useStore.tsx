/**
 * The store of the app (07 §7): sales, cash and service orders happen in one store, so a user
 * who sees more than one chooses it (SelectStore), and the choice is kept per company on the
 * device. The stores are those of the membership (empty in /auth/me = every store).
 */
import React, {createContext, useCallback, useContext, useEffect, useMemo, useState} from 'react';
import Storage from '@react-native-async-storage/async-storage';
import {useQuery} from '@tanstack/react-query';

import {api} from '../api/client';
import type {Store} from '../api/types';
import {useAuth} from './useAuth';
import {NetworkError} from '../api/errors';
import {useSyncHandles} from '../sync/context';

interface StoreContextValue {
  stores: Store[];
  storeId: string | null;
  store: Store | null;
  setStoreId: (id: string) => void;
  loading: boolean;
  /** The list could not be read (no connection, an error of the API). */
  error: unknown;
  retry: () => void;
  /** More than one store and none chosen yet: SelectStore comes before the app. */
  choosing: boolean;
}

const StoreContext = createContext<StoreContextValue | null>(null);

const key = (companyId: string) => `decisao.store.${companyId}`;

export function StoreProvider({children}: {children: React.ReactNode}) {
  const {status, company, stores: allowed} = useAuth();
  const companyId = status === 'signedIn' ? company?.id : undefined;
  const {db} = useSyncHandles();
  const query = useQuery({
    queryKey: ['stores', companyId, 'switcher', db ? 'db' : 'api'],
    queryFn: async ({signal}) => {
      try {
        return await api.page<Store>('/stores', {page: 0, size: 100, sort: 'name'}, signal);
      } catch (error) {
        // Without connection, the stores the local database keeps (13 §4.4)
        if (!(error instanceof NetworkError) || !db) throw error;
        const rows = (await db.all<{json: string}>('select json from store order by name collate nocase')).map(
          (row) => JSON.parse(row.json) as Store,
        );
        if (!rows.length) throw error;
        return {rows, total: rows.length};
      }
    },
    enabled: !!companyId,
    staleTime: 10 * 60_000,
  });

  const stores = useMemo(() => {
    const rows = query.data?.rows ?? [];
    return allowed.length ? rows.filter((store) => allowed.includes(store.id)) : rows;
  }, [query.data, allowed]);

  // The choice kept on the device, read once per company (until then, of another company)
  const [kept, setKept] = useState<{companyId: string; id: string | null} | null>(null);
  useEffect(() => {
    if (!companyId) return;
    let cancelled = false;
    Storage.getItem(key(companyId))
      .catch(() => null)
      .then((id) => !cancelled && setKept({companyId, id}));
    return () => {
      cancelled = true;
    };
  }, [companyId]);
  const storeId = kept && kept.companyId === companyId ? kept.id : undefined;

  const setStoreId = useCallback(
    (id: string) => {
      if (!companyId) return;
      setKept({companyId, id});
      Storage.setItem(key(companyId), id).catch(() => {});
    },
    [companyId],
  );

  // A kept store the user no longer sees; a single store is always the one
  const loading = !!companyId && (query.isLoading || storeId === undefined);
  const chosen = storeId && stores.some((store) => store.id === storeId) ? storeId : null;
  const effective = chosen ?? (stores.length === 1 ? stores[0].id : null);

  const value = useMemo<StoreContextValue>(
    () => ({
      stores,
      storeId: effective,
      store: stores.find((store) => store.id === effective) ?? null,
      setStoreId,
      loading,
      error: query.error,
      retry: () => void query.refetch(),
      choosing: !loading && !query.error && stores.length > 1 && !effective,
    }),
    [stores, effective, setStoreId, loading, query],
  );

  return <StoreContext.Provider value={value}>{children}</StoreContext.Provider>;
}

export function useStore(): StoreContextValue {
  const context = useContext(StoreContext);
  if (!context) throw new Error('useStore must be used within StoreProvider');
  return context;
}
