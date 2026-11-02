/**
 * The store of the screens (06 §6, the store switcher): the stores of the membership (empty
 * in /auth/me = every store of the company), and the one chosen, kept per company in this
 * browser. null = every store the user sees.
 */
import { createContext, ReactNode, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api } from '@/api/client';
import type { Store } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { STALE } from './query-provider';

interface StoreContextValue {
  stores: Store[];
  /** The store chosen; null = all the user sees. */
  storeId: string | null;
  store: Store | null;
  setStoreId: (id: string | null) => void;
  loading: boolean;
}

const StoreContext = createContext<StoreContextValue | null>(null);

const key = (companyId: string) => `decisao.store.${companyId}`;

function remembered(companyId: string | undefined): string | null {
  if (!companyId) return null;
  try {
    return localStorage.getItem(key(companyId));
  } catch {
    return null;
  }
}

export function StoreProvider({ children }: { children: ReactNode }) {
  const { company, stores: allowedStores, can } = useAuth();
  const companyId = company?.id;
  const query = useQuery({
    queryKey: ['stores', companyId, 'switcher'],
    queryFn: ({ signal }) => api.page<Store>('/stores', { page: 0, size: 100, sort: 'name' }, signal),
    enabled: !!companyId && can('stores.read'),
    staleTime: STALE.register,
  });

  const stores = useMemo(() => {
    const rows = query.data?.rows ?? [];
    return allowedStores.length ? rows.filter((store) => allowedStores.includes(store.id)) : rows;
  }, [query.data, allowedStores]);

  const [storeId, setStoreIdState] = useState<string | null>(() => remembered(companyId));

  // Another company: its own choice
  useEffect(() => setStoreIdState(remembered(companyId)), [companyId]);

  // A remembered store the user no longer sees; and a single store is always chosen
  useEffect(() => {
    if (query.isLoading) return;
    if (storeId && !stores.some((store) => store.id === storeId)) setStoreIdState(null);
    else if (!storeId && stores.length === 1) setStoreIdState(stores[0].id);
  }, [stores, storeId, query.isLoading]);

  const setStoreId = useCallback(
    (id: string | null) => {
      setStoreIdState(id);
      if (!companyId) return;
      try {
        if (id) localStorage.setItem(key(companyId), id);
        else localStorage.removeItem(key(companyId));
      } catch {
        // Blocked storage: the choice lasts while the tab is open
      }
    },
    [companyId],
  );

  const value = useMemo<StoreContextValue>(
    () => ({
      stores,
      storeId,
      store: stores.find((store) => store.id === storeId) ?? null,
      setStoreId,
      loading: query.isLoading,
    }),
    [stores, storeId, setStoreId, query.isLoading],
  );

  return <StoreContext.Provider value={value}>{children}</StoreContext.Provider>;
}

export function useStore(): StoreContextValue {
  const context = useContext(StoreContext);
  if (!context) throw new Error('useStore must be used within StoreProvider');
  return context;
}
