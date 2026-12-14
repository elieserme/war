/**
 * What goes stale when a document is concluded. A sale, a service order, a receipt or a
 * settlement also moves the stock, the titles, the accounts, the cash session and the numbers of
 * the dashboard: each screen used to refresh only its own list, and the others showed the old
 * data until a reload. Only the queries on screen are fetched again; the rest on their next use.
 */
import type { QueryClient } from '@tanstack/react-query';

export type BusinessEvent = 'sale' | 'serviceOrder' | 'receipt' | 'settlement';

const FINANCE = ['financial-installments', 'financial-titles', 'financial-accounts', 'financial-transactions', 'statement'];

/** The first element of the query keys each event makes stale */
const AFFECTED: Record<BusinessEvent, string[]> = {
  sale: ['sales-orders', 'cash-sessions', 'dashboard', 'products', ...FINANCE],
  serviceOrder: ['service-orders', 'cash-sessions', 'dashboard', 'products', ...FINANCE],
  receipt: ['purchase-orders', 'purchase-receipts', 'dashboard', 'products', ...FINANCE],
  settlement: ['cash-sessions', 'dashboard', ...FINANCE],
};

/** The events that move the stock (its queries are the ones whose key starts with "stock") */
const MOVES_STOCK: BusinessEvent[] = ['sale', 'serviceOrder', 'receipt'];

export function invalidateAfter(queryClient: QueryClient, event: BusinessEvent): void {
  const keys = new Set(AFFECTED[event]);
  const stock = MOVES_STOCK.includes(event);
  void queryClient.invalidateQueries({
    predicate: (query) => {
      const first = String(query.queryKey[0]);
      return keys.has(first) || (stock && first.startsWith('stock'));
    },
  });
}
