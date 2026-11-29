/**
 * The data of the sale journey (07 §9): the payment methods of the PDV, the cash session, the
 * customers, the totals of the server and the receipt.
 */
import {useEffect, useState} from 'react';
import {useInfiniteQuery, useQuery} from '@tanstack/react-query';

import {api} from './client';
import {ApiError, NetworkError} from './errors';
import type {CashSession, FinancialAccount, Partner, PaymentMethod, SalesOrder, SalesPrint} from './types';
import {useAuth} from '../hooks/useAuth';
import {searchCustomers} from '../db/queries';
import {openSession, posMethods} from '../sync/sale';
import {LOCAL, useLocalDb} from '../sync/context';
import {cartToBody, type Cart} from '../shared/sale';

/** The active methods of the PDV (available_in_pos), in their order: the local database's once loaded. */
export function usePaymentMethods() {
  const {company} = useAuth();
  const db = useLocalDb();
  return useQuery({
    queryKey: ['payment-methods', company?.id, 'pos', db ? LOCAL : 'api'],
    enabled: !!company,
    staleTime: 5 * 60_000,
    queryFn: async () =>
      db
        ? posMethods(db)
        : (await api.get<PaymentMethod[]>('/payment-methods', {size: 200, sort: 'sortOrder,name', active: true})).filter(
            (method) => method.availableInPos,
          ),
  });
}

/**
 * The open cash session of the user in the store; null when there is none (404). Without
 * connection, the one the last sync brought (13 §4.1).
 */
export function useCurrentCash(storeId: string | null, enabled = true) {
  const {company, user} = useAuth();
  const db = useLocalDb();
  return useQuery({
    queryKey: ['cash-sessions', company?.id, 'current', storeId, db ? LOCAL : 'api'],
    enabled: enabled && !!company && !!storeId,
    queryFn: async () => {
      try {
        return await api.get<CashSession>('/cash-sessions/current', {storeId});
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) return null;
        if (error instanceof NetworkError && db && user && storeId) return openSession(db, storeId, user.id);
        throw error;
      }
    },
  });
}

/** The cash accounts a session may use in the store: the store's first, then those of no store. */
export function useCashAccounts(storeId: string | null) {
  const {company} = useAuth();
  return useQuery({
    queryKey: ['financial-accounts', company?.id, 'cash', storeId],
    enabled: !!company && !!storeId,
    queryFn: async () => {
      const rows = await api.get<FinancialAccount[]>('/financial-accounts', {kind: 'cash', active: true, size: 50, sort: 'name'});
      return rows
        .filter((account) => !account.storeId || account.storeId === storeId)
        .sort((a, b) => Number(b.storeId === storeId) - Number(a.storeId === storeId));
    },
  });
}

const PAGE = 20;

/** The customers of a search by name, CPF/CNPJ or phone: from the local database once it has them (13 §5.4). */
export function useCustomers(q: string) {
  const {company} = useAuth();
  const db = useLocalDb();
  return useInfiniteQuery({
    queryKey: ['partners', company?.id, 'customers', q, db ? LOCAL : 'api'],
    enabled: !!company,
    initialPageParam: 0,
    queryFn: ({pageParam}) =>
      db
        ? searchCustomers(db, q, pageParam, PAGE)
        : api.page<Partner>('/partners', {q, isCustomer: true, active: true, page: pageParam, size: PAGE, sort: 'name'}),
    getNextPageParam: (last, pages) => (pages.length * PAGE < last.total ? pages.length : undefined),
  });
}

/**
 * The totals of the server (POST /sales-orders/calculate), 400 ms after the last change of the cart;
 * the error (a product inactive, a discount above the limit, no connection) comes with them.
 */
export function useServerTotals(cart: Cart, storeId: string | null) {
  const {company} = useAuth();
  const body = storeId && cart.lines.length ? cartToBody(cart, storeId) : null;
  const key = JSON.stringify(body);
  const [debounced, setDebounced] = useState(key);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(key), 400);
    return () => clearTimeout(timer);
  }, [key]);
  const query = useQuery<SalesOrder>({
    queryKey: ['sales-orders', company?.id, 'calculate', debounced],
    enabled: debounced !== 'null',
    retry: false,
    placeholderData: (previous) => previous,
    queryFn: ({signal}) => api.post<SalesOrder>('/sales-orders/calculate', JSON.parse(debounced), {signal}),
  });
  const fresh = key === debounced && !query.isFetching && !query.isError;
  return {
    server: fresh ? query.data : undefined,
    error: key === debounced ? query.error : null,
    calculating: key !== debounced || query.isFetching,
  };
}

export const salePrint = (id: string) => api.get<SalesPrint>(`/sales-orders/${id}/print`);
