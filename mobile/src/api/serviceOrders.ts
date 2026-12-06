/**
 * The data of the service orders (07 §10): the list (mine or all, by status, by text), an order
 * and its files (kept on the device for reading, 07 §10.5), the names of the customers and the
 * technicians, and the questionnaire of the opening.
 */
import {useInfiniteQuery, useQuery, useQueryClient} from '@tanstack/react-query';

import {api} from './client';
import {NetworkError} from './errors';
import {listServiceOrders, partnerNames, serviceOrderQuestions} from '../db/queries';
import {sharePdf} from '../lib/sharePdf';
import {LOCAL, useLocalDb, useOffline} from '../sync/context';
import {read, upsert} from '../sync/mirror';
import type {Schema, ServiceOrder, ServiceOrderAttachment, ServiceOrderPrint, ServiceOrderQuestion, ServiceOrderStatus} from './types';
import {useAuth} from '../hooks/useAuth';
import {activeQuestions} from '../shared/serviceOrder';
import {serviceOrderReceiptHtml} from '../shared/serviceOrderReceipt';
import type {Db} from '../db/types';
import {keepHeading, type CompanyFallback} from '../sync/sale';
import {localOrderPrint} from '../sync/serviceOrder';

const PAGE = 20;
const persist = {persist: true};

export interface OrderFilter {
  /** mine: assigned to the user (without view_all the API answers only those anyway) */
  scope: 'mine' | 'all';
  statuses: ServiceOrderStatus[];
  q: string;
}

/**
 * The local database keeps the user's orders (13 §3.2): "mine", and everything for who sees only
 * their own, come from it; "all" of who sees every order comes from the API.
 */
export function useServiceOrders(filter: OrderFilter) {
  const {company, user, can} = useAuth();
  // Without view_all the API already answers only the user's orders
  const mine = filter.scope === 'mine' && can('service_orders.view_all') ? user?.id : undefined;
  const localDb = useLocalDb();
  const db = filter.scope === 'all' && can('service_orders.view_all') ? null : localDb;
  return useInfiniteQuery({
    queryKey: ['service-orders', company?.id, 'list', filter, mine, db ? LOCAL : 'api'],
    enabled: !!company,
    meta: persist,
    initialPageParam: 0,
    queryFn: ({pageParam}) =>
      db
        ? listServiceOrders(db, {statuses: filter.statuses, q: filter.q, technicianId: mine}, pageParam, PAGE)
        : api.page<ServiceOrder>('/service-orders', {
        q: filter.q,
        'status:in': filter.statuses,
        technicianId: mine,
        page: pageParam,
        size: PAGE,
        sort: 'promisedAt,-number',
      }),
    getNextPageParam: (last, pages) => (pages.length * PAGE < last.total ? pages.length : undefined),
  });
}

/** An order: the local database's, else (another technician's) the API's */
export function useServiceOrder(id: string) {
  const db = useLocalDb();
  const {company} = useAuth();
  return useQuery({
    queryKey: ['service-orders', 'one', company?.id, id, db ? LOCAL : 'api'],
    meta: persist,
    queryFn: async () => (db && (await read<ServiceOrder>(db, 'service_order', id))) || api.get<ServiceOrder>(`/service-orders/${id}`),
  });
}

/** Updates both the local SQLite mirror and the exact React Query cache entry after an OS mutation. */
export function useCacheServiceOrder() {
  const db = useLocalDb();
  const {company} = useAuth();
  const queryClient = useQueryClient();
  return async (order: ServiceOrder) => {
    if (db) await upsert(db, 'service_order', order as unknown as Record<string, unknown>).catch(() => undefined);
    queryClient.setQueryData(['service-orders', 'one', company?.id, order.id, db ? LOCAL : 'api'], order);
    queryClient.invalidateQueries({queryKey: ['service-orders']});
  };
}

export function useAttachments(id: string, enabled = true) {
  return useQuery({
    queryKey: ['service-orders', 'one', id, 'attachments'],
    meta: persist,
    enabled,
    // The links are signed for a while: read again after some minutes
    staleTime: 5 * 60_000,
    queryFn: () => api.get<ServiceOrderAttachment[]>(`/service-orders/${id}/attachments`),
  });
}

/** The names of the partners of the ids (the customers of a page of orders) */
export function usePartnerNames(ids: (string | null | undefined)[]) {
  const {company, can} = useAuth();
  const unique = [...new Set(ids.filter((id): id is string => !!id))].sort();
  const db = useLocalDb();
  const query = useQuery({
    queryKey: ['partners', company?.id, 'names', unique, db ? LOCAL : 'api'],
    enabled: unique.length > 0 && can('partners.read'),
    meta: persist,
    staleTime: 10 * 60_000,
    queryFn: async () => {
      const local = db ? await partnerNames(db, unique) : new Map<string, string>();
      const missing = unique.filter((id) => !local.has(id));
      const remote = missing.length
        ? await api.get<{id: string; name: string}[]>('/partners', {'id:in': missing, size: missing.length}).catch(() => [])
        : [];
      return [...[...local].map(([id, name]) => ({id, name})), ...remote];
    },
  });
  return new Map((query.data ?? []).map((partner) => [partner.id, partner.name]));
}

/** The active users of the company (the technicians to assign; users.read) */
export function useMembers() {
  const {company, can} = useAuth();
  return useQuery({
    queryKey: ['users', company?.id, 'members'],
    enabled: !!company && can('users.read'),
    staleTime: 10 * 60_000,
    queryFn: async () => (await api.page<Schema<'MemberView'>>('/users', {page: 0, size: 200})).rows.filter((m) => m.status === 'active'),
  });
}

/**
 * The active questions of the questionnaire of the opening, by position (service_order_questions
 * .read): the API's with connection; without it (or when the API cannot be reached), the ones the
 * last sync kept on the device.
 */
export function useServiceOrderQuestions() {
  const {company, can} = useAuth();
  const db = useLocalDb();
  const local = useOffline() && !!db;
  return useQuery({
    queryKey: ['service-order-questions', company?.id, local ? LOCAL : 'api'],
    enabled: !!company && can('service_order_questions.read'),
    meta: persist,
    staleTime: 5 * 60_000,
    // Without connection nor the local database the wizard goes on without the step at once
    retry: (failures, error) => !(error instanceof NetworkError) && failures < 2,
    queryFn: async () => {
      if (!local) {
        try {
          return activeQuestions(
            await api.get<ServiceOrderQuestion[]>('/service-order-questions', {active: true, sort: 'position', size: 200}),
          );
        } catch (error) {
          if (!(error instanceof NetworkError) || !db) throw error;
        }
      }
      return db ? serviceOrderQuestions(db) : [];
    },
  });
}

export const serviceOrderPrint = (id: string) => api.get<ServiceOrderPrint>(`/service-orders/${id}/print`);

/**
 * The receipt of the order of now (entry, or delivery once delivered) as an A4 PDF, to the share
 * sheet. An order kept on the device and not sent yet (13 §4.3) has its receipt of entry made here.
 */
export async function shareServiceOrderReceipt(id: string, title: string, local?: {db: Db; waiting: boolean; fallback: CompanyFallback}) {
  let data: ServiceOrderPrint | null = null;
  let provisional = false;
  if (local?.waiting) {
    data = await localOrderPrint(local.db, id, local.fallback);
    provisional = data !== null;
  }
  if (!data) {
    data = await serviceOrderPrint(id);
    if (local) await keepHeading(local.db, data).catch(() => undefined);
  }
  await sharePdf(serviceOrderReceiptHtml(data, provisional), title);
}
