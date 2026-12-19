import { ReservationPanel } from './pending-stock-actions';
/** Estoque > Saldos (06 §5): the balance of each product in each warehouse, below the minimum in red. */
import { useMemo } from 'react';
import type { ColumnDef, HeaderContext } from '@/components/erp/data-table/table';
import { useNavigate, useSearchParams } from 'react-router';
import { type StockBalanceRow, useWarehouses } from '@/api/stock';
import { cn } from '@/lib/utils';
import { formatDateTime, formatMoney, formatQuantity, toNumber } from '@/shared/format';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { PageToolbar } from '@/layouts/app/components/page-header';

const ALL = '__all__';

/** Below the minimum: the available quantity under minStock (a minimum of 0 is no minimum). */
export const belowMinimum = (row: Pick<StockBalanceRow, 'available' | 'minStock'>) => toNumber(row.minStock) > 0 && toNumber(row.available) < toNumber(row.minStock);

export function useFilter() {
  const [params, setParams] = useSearchParams();
  const set = (key: string, value: string | null) => {
    const copy = new URLSearchParams(params);
    if (value) copy.set(key, value);
    else copy.delete(key);
    copy.delete('page');
    setParams(copy);
  };
  return [params, set] as const;
}

export function WarehouseFilter({ value, onChange }: { value: string | null; onChange: (value: string | null) => void }) {
  const warehouses = useWarehouses();
  return (
    <Select value={value ?? ALL} onValueChange={(next) => onChange(next === ALL ? null : next)}>
      <SelectTrigger size="sm" className="w-48" aria-label="Depósito">
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        <SelectItem value={ALL}>Todos os depósitos</SelectItem>
        {(warehouses.data ?? []).map((warehouse) => (
          <SelectItem key={warehouse.id} value={warehouse.id}>
            {warehouse.name} ({warehouse.code})
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

const header = (title: string) =>
  function Header({ column }: HeaderContext<StockBalanceRow, unknown>) {
    return <DataTableColumnHeader column={column} title={title} />;
  };

export function BalancesPage() {
  const navigate = useNavigate();
  const [params, setFilter] = useFilter();

  const columns = useMemo<ColumnDef<StockBalanceRow>[]>(
    () => [
      {
        id: 'name',
        header: header('Produto'),
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate font-medium text-foreground">{row.original.name}</div>
            <div className="text-xs text-muted-foreground">{row.original.sku}</div>
          </div>
        ),
        size: 240,
      },
      {
        id: 'warehouse',
        header: header('Depósito'),
        cell: ({ row }) => (
          <span>
            {row.original.warehouseName} <span className="text-xs text-muted-foreground">{row.original.warehouseCode}</span>
          </span>
        ),
        size: 130,
      },
      { id: 'quantity', header: header('Saldo'), cell: ({ row }) => <div className="text-end">{formatQuantity(row.original.quantity)}</div>, size: 75, meta: { headerClassName: 'text-end' } },
      { id: 'reserved', header: header('Reservado'), cell: ({ row }) => <div className="text-end text-muted-foreground">{toNumber(row.original.reserved) ? formatQuantity(row.original.reserved) : '—'}</div>, size: 95, meta: { headerClassName: 'text-end' } },
      {
        id: 'available',
        header: header('Disponível'),
        cell: ({ row }) => <div className={cn('text-end font-medium text-foreground', belowMinimum(row.original) && 'text-red-600')}>{formatQuantity(row.original.available)}</div>,
        size: 100,
        meta: { headerClassName: 'text-end' },
      },
      { id: 'minStock', header: header('Mínimo'), cell: ({ row }) => <div className="text-end text-muted-foreground">{toNumber(row.original.minStock) ? formatQuantity(row.original.minStock) : '—'}</div>, size: 75, meta: { headerClassName: 'text-end' } },
      { id: 'averageCost', header: header('Custo médio'), cell: ({ row }) => <div className="text-end">{row.original.averageCost === null ? '—' : formatMoney(row.original.averageCost)}</div>, size: 110, meta: { headerClassName: 'text-end' } },
      { id: 'lastMovementAt', header: header('Última mov.'), cell: ({ row }) => <span className="text-sm text-muted-foreground">{formatDateTime(row.original.lastMovementAt)}</span>, size: 130 },
    ],
    [],
  );

  return (
    <div>
      <PageToolbar />
      <ReservationPanel />
      <DataTable<StockBalanceRow>
        resource="/stock/balances"
        columns={columns}
        searchPlaceholder="Produto, SKU ou código de barras"
        getRowId={(row) => `${row.productId}:${row.warehouseId}`}
        onRowClick={(row) => navigate(`/registry/products/${row.productId}`)}
        toolbar={
          <>
            <WarehouseFilter value={params.get('warehouseId')} onChange={(value) => setFilter('warehouseId', value)} />
            <div className="flex items-center gap-2">
              <Switch id="below-min" checked={params.get('belowMin') === 'true'} onCheckedChange={(value) => setFilter('belowMin', value ? 'true' : null)} />
              <Label htmlFor="below-min" className="text-sm font-normal">
                Abaixo do mínimo
              </Label>
            </div>
            <div className="flex items-center gap-2">
              <Switch id="non-zero" checked={params.get('nonZero') === 'true'} onCheckedChange={(value) => setFilter('nonZero', value ? 'true' : null)} />
              <Label htmlFor="non-zero" className="text-sm font-normal">
                Com saldo
              </Label>
            </div>
          </>
        }
      />
    </div>
  );
}
