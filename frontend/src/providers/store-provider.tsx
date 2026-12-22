/**
 * The store of the screens (06 §6, the store switcher): the stores of the membership, and the one chosen, kept per user and company in this
 * browser. null = every store the user sees.
 */
import { createContext, ReactNode, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { storePreference, visibleStores } from '@/api/identity';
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

function remembered(scope: string | undefined): string | null {
  if (!scope) return null;
  try {
    return localStorage.getItem(scope);
  } catch {
    return null;
  }
}

export function StoreProvider({ children }: { children: ReactNode }) {
  const { user, company, stores: allowedStores, can } = useAuth();
  const companyId = company?.id;
  const scope = storePreference(user?.id, companyId);
  const query = useQuery({
    queryKey: ['stores', companyId, 'switcher', user?.id],
    queryFn: ({ signal }) => api.page<Store>('/stores', { page: 0, size: 100, sort: 'name' }, signal),
    enabled: !!companyId && can('stores.read'),
    staleTime: STALE.register,
  });

  const stores = useMemo(() => {
    const rows = query.data?.rows ?? [];
    return visibleStores(rows, allowedStores);
  }, [query.data, allowedStores]);

  const [choice, setChoice] = useState(() => ({ scope, id: remembered(scope) }));
  useEffect(() => setChoice({ scope, id: remembered(scope) }), [scope]);

  const setStoreId = useCallback(
    (id: string | null) => {
      if (!scope) return;
      setChoice({ scope, id });
      try {
        if (id) localStorage.setItem(scope, id);
        else localStorage.removeItem(scope);
      } catch {
        // Blocked storage: the choice lasts while the tab is open
      }
    },
    [scope],
  );

  const selected = stores.length === 1 ? stores[0] : stores.find((store) => scope === choice.scope && store.id === choice.id) ?? null;
  const value = useMemo<StoreContextValue>(
    () => ({
      stores,
      storeId: selected?.id ?? null,
      store: selected,
      setStoreId,
      loading: query.isLoading,
    }),
    [stores, selected, setStoreId, query.isLoading],
  );

  return <StoreContext.Provider value={value}>{children}</StoreContext.Provider>;
}

export function useStore(): StoreContextValue {
  const context = useContext(StoreContext);
  if (!context) throw new Error('useStore must be used within StoreProvider');
  return context;
}
