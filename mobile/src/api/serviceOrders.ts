/**
 * The data of the service orders (07 §10): the list (mine or all, by status, by text), an order
 * and its files (kept on the device for reading, 07 §10.5), the names of the customers and the
 * technicians.
 */
import {Share} from 'react-native';
import * as Print from 'expo-print';
import * as Sharing from 'expo-sharing';
import {useInfiniteQuery, useQuery} from '@tanstack/react-query';

import {api} from './client';
import type {Schema, ServiceOrder, ServiceOrderAttachment, ServiceOrderPrint, ServiceOrderStatus} from './types';
import {useAuth} from '../hooks/useAuth';
import {serviceOrderReceiptHtml} from '../shared/serviceOrderReceipt';

const PAGE = 20;
const persist = {persist: true};

export interface OrderFilter {
  /** mine: assigned to the user (without view_all the API answers only those anyway) */
  scope: 'mine' | 'all';
  statuses: ServiceOrderStatus[];
  q: string;
}

export function useServiceOrders(filter: OrderFilter) {
  const {company, user, can} = useAuth();
  // Without view_all the API already answers only the user's orders
  const mine = filter.scope === 'mine' && can('service_orders.view_all') ? user?.id : undefined;
  return useInfiniteQuery({
    queryKey: ['service-orders', company?.id, 'list', filter, mine],
    enabled: !!company,
    meta: persist,
    initialPageParam: 0,
    queryFn: ({pageParam}) =>
      api.page<ServiceOrder>('/service-orders', {
        q: filter.q,
        'status:in': filter.statuses,
        technicianId: mine,
        page: pageParam,
        size: PAGE,
        sort: ['promisedAt,asc', 'number,desc'],
      }),
    getNextPageParam: (last, pages) => (pages.length * PAGE < last.total ? pages.length : undefined),
  });
}

export function useServiceOrder(id: string) {
  return useQuery({queryKey: ['service-orders', 'one', id], meta: persist, queryFn: () => api.get<ServiceOrder>(`/service-orders/${id}`)});
}

export function useAttachments(id: string) {
  return useQuery({
    queryKey: ['service-orders', 'one', id, 'attachments'],
    meta: persist,
    // The links are signed for a while: read again after some minutes
    staleTime: 5 * 60_000,
    queryFn: () => api.get<ServiceOrderAttachment[]>(`/service-orders/${id}/attachments`),
  });
}

/** The names of the partners of the ids (the customers of a page of orders) */
export function usePartnerNames(ids: (string | null | undefined)[]) {
  const {company, can} = useAuth();
  const unique = [...new Set(ids.filter((id): id is string => !!id))].sort();
  const query = useQuery({
    queryKey: ['partners', company?.id, 'names', unique],
    enabled: unique.length > 0 && can('partners.read'),
    meta: persist,
    staleTime: 10 * 60_000,
    queryFn: () => api.get<{id: string; name: string}[]>('/partners', {'id:in': unique, size: unique.length}),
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

export const serviceOrderPrint = (id: string) => api.get<ServiceOrderPrint>(`/service-orders/${id}/print`);

/** The receipt of the order of now (entry, or delivery once delivered) as an A4 PDF, to the share sheet. */
export async function shareServiceOrderReceipt(id: string, title: string) {
  const data = await serviceOrderPrint(id);
  const {uri} = await Print.printToFileAsync({html: serviceOrderReceiptHtml(data)});
  if (await Sharing.isAvailableAsync()) {
    await Sharing.shareAsync(uri, {mimeType: 'application/pdf', UTI: 'com.adobe.pdf', dialogTitle: title});
  } else {
    await Share.share({url: uri});
  }
}
