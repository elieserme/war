/**
 * Estoque (04 §11, 06 §5): warehouses, balances, movements, manual adjustments, transfers and
 * inventory counts. The labels mirror api/internal/util/enums.go.
 */
import { useMemo } from 'react';
import { type UseQueryResult, useQueries, useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { STALE } from '@/providers/query-provider';
import { api } from './client';

export interface Warehouse {
  id: string;
  storeId: string;
  code: string;
  name: string;
  isDefault: boolean;
  allowSale: boolean;
  active: boolean;
}

export interface StockBalanceRow {
  productId: string;
  sku: string;
  name: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  storeId: string;
  quantity: string;
  reserved: string;
  available: string;
  /** null without products.view_cost */
  averageCost: string | null;
  minStock: string | null;
  lastMovementAt: string | null;
}

export type Direction = 'in' | 'out';

export interface StockMovement {
  id: string;
  productId: string;
  sku: string;
  name: string;
  warehouseId: string;
  warehouseCode: string;
  direction: Direction;
  reason: string;
  quantity: string;
  unitCost: string | null;
  totalCost: string | null;
  balanceAfter: string;
  averageCostAfter: string | null;
  sourceType: string | null;
  sourceId: string | null;
  reversalOf: string | null;
  notes: string | null;
  occurredAt: string;
  createdBy: string | null;
  /** the lots or serial numbers this movement moved (04 §6.3) */
  lots: { lotId: string; code: string; quantity: string }[];
}

export type TransferStatus = 'in_transit' | 'draft' | 'completed' | 'cancelled';

export interface PendingLine {
  id?: string;
  productId: string;
  variantId?: string;
  quantity: string;
  remaining?: string;
  consumed?: string;
  inTransit?: string;
  received?: string;
  lost?: string;
  lossReason?: string;
  pendingLots?: { code: string; quantity: string }[] | null;
}

export interface StockTransfer {
  id: string;
  code: string;
  fromWarehouseId: string;
  toWarehouseId: string;
  status: TransferStatus;
  completedAt: string | null;
  notes: string | null;
  items: (PendingLine & { lots?: import('./lots').LotInput[] })[];
  createdAt?: string;
}

export type CountStatus = 'pending_approval' | 'open' | 'counting' | 'closed' | 'cancelled';
export type CountScope = 'full' | 'category' | 'selected';

export interface InventoryCountItem {
  variantId?: string;
  id?: string;
  productId: string;
  expectedQuantity: string | null;
  countedQuantity: string | null;
  difference?: string | null;
  countedBy: string | null;
  countedAt: string | null;
}

export interface InventoryCount {
  blind?: boolean;
  id: string;
  code: string;
  warehouseId: string;
  scope: CountScope;
  categoryId: string | null;
  status: CountStatus;
  startedAt: string | null;
  closedAt: string | null;
  notes: string | null;
  items: InventoryCountItem[];
  createdAt?: string;
}

export const MOVEMENT_REASON: Record<string, string> = {
  initial: 'Saldo inicial',
  purchase: 'Compra',
  sale: 'Venda',
  sale_return: 'Devolução de venda',
  service_order: 'Ordem de serviço',
  service_order_return: 'Devolução de OS',
  adjustment: 'Ajuste',
  transfer_in: 'Transferência (entrada)',
  transfer_out: 'Transferência (saída)',
  inventory: 'Inventário',
  loss: 'Perda',
  internal_use: 'Uso interno',
  reversal: 'Estorno',
};

/** The reasons of a manual adjustment and the direction each one allows (null = both). */
export const ADJUSTMENT_REASONS: { value: string; label: string; direction: Direction | null }[] = [
  { value: 'adjustment', label: 'Ajuste', direction: null },
  { value: 'loss', label: 'Perda', direction: 'out' },
  { value: 'internal_use', label: 'Uso interno', direction: 'out' },
  { value: 'initial', label: 'Saldo inicial', direction: 'in' },
];

export const TRANSFER_STATUS: Record<TransferStatus, string> = { in_transit: 'Em trânsito', draft: 'Rascunho', completed: 'Concluída', cancelled: 'Cancelada' };
export const COUNT_STATUS: Record<CountStatus, string> = { pending_approval: 'Aguardando aprovação', open: 'Aberto', counting: 'Em contagem', closed: 'Fechado', cancelled: 'Cancelado' };
export const COUNT_SCOPE: Record<CountScope, string> = { full: 'Todos os produtos', category: 'Uma categoria', selected: 'Produtos escolhidos' };

/** The warehouses of the company (active ones), for the selects. */
export function useWarehouses() {
  const { company, can } = useAuth();
  return useQuery({
    queryKey: ['warehouses', company?.id, 'options'],
    queryFn: ({ signal }) => api.get<Warehouse[]>('/warehouses', { size: 200, sort: 'name', active: 'true' }, { signal }),
    enabled: !!company && can('warehouses.read'),
    staleTime: STALE.register,
  });
}

/** The warehouse a document of the store uses when it names none: the default of the store. */
export function defaultWarehouseOf(warehouses: Warehouse[] | undefined, storeId: string | null | undefined): string | null {
  return warehouses?.find((warehouse) => warehouse.storeId === storeId && warehouse.isDefault)?.id ?? null;
}

/** "Depósito (código)" of an id. */
export function warehouseLabel(warehouses: Warehouse[] | undefined, id: string | null | undefined): string {
  const found = warehouses?.find((warehouse) => warehouse.id === id);
  return found ? `${found.name} (${found.code})` : '—';
}

export interface ProductName {
  id: string;
  sku: string;
  name: string;
}

/** Ids per request of names: under the largest page of the API (500) and a URL any proxy takes. */
const NAMES_PER_REQUEST = 100;

const joinNames = (results: UseQueryResult<ProductName[]>[]) => results.flatMap((result) => result.data ?? []);

/**
 * The names of the products of a document (the items carry only the id). A count of the whole
 * stock has thousands of items: the ids go in requests of NAMES_PER_REQUEST.
 */
export function useProductNames(ids: string[]) {
  const { company } = useAuth();
  const key = [...new Set(ids)].sort().join(',');
  const chunks = useMemo(() => {
    const unique = key ? key.split(',') : [];
    const parts: string[][] = [];
    for (let i = 0; i < unique.length; i += NAMES_PER_REQUEST) parts.push(unique.slice(i, i + NAMES_PER_REQUEST));
    return parts;
  }, [key]);
  const products = useQueries({
    queries: chunks.map((part) => ({
      queryKey: ['products', company?.id, 'names', part],
      queryFn: ({ signal }: { signal: AbortSignal }) =>
        api.get<ProductName[]>('/products', { 'id:in': part, size: part.length }, { signal }),
      staleTime: STALE.register,
    })),
    combine: joinNames,
  });
  // The same Map while the names are the same: a useMemo that depends on it is not undone
  return useMemo(() => new Map(products.map((product) => [product.id, product])), [products]);
}

/** The names of partners (suppliers of the purchases), by id. */
export function usePartnerNames(ids: (string | null | undefined)[]) {
  const { company, can } = useAuth();
  const unique = [...new Set(ids.filter((id): id is string => !!id))].sort();
  const query = useQuery({
    queryKey: ['partners', company?.id, 'names', unique],
    queryFn: ({ signal }) => api.get<{ id: string; name: string }[]>('/partners', { 'id:in': unique, size: unique.length }, { signal }),
    enabled: unique.length > 0 && can('partners.read'),
    staleTime: STALE.register,
  });
  return useMemo(() => new Map((query.data ?? []).map((partner) => [partner.id, partner.name])), [query.data]);
}

/** The name of one partner (cells of the lists: the same id is fetched once). */
export function PartnerName({ id }: { id: string | null | undefined }) {
  const names = usePartnerNames([id]);
  return id ? (names.get(id) ?? '…') : '—';
}
