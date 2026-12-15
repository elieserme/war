/**
 * Estoque > Movimentações (06 §5): the entries and exits by product, warehouse, reason and
 * period, with the source document; a manual movement can be reversed (stock.adjust).
 */
import { useMemo } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { ArrowDownLeft, ArrowUpRight, Undo2 } from '@/components/icons';
import { Link } from 'react-router';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { MOVEMENT_REASON, type StockMovement } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { formatDateTime, formatMoney, formatQuantity } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Input } from '@/components/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { useUserNames } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { useFilter, WarehouseFilter } from './balances-page';

const ALL = '__all__';

/** The page of the document that moved the stock. */
export function sourceLink(movement: Pick<StockMovement, 'sourceType' | 'sourceId'>): { to: string; label: string } | null {
  if (!movement.sourceId) return null;
  switch (movement.sourceType) {
    case 'sales_order':
      return { to: `/sales/orders/${movement.sourceId}`, label: 'Venda' };
    case 'service_order':
      return { to: `/service-orders/${movement.sourceId}`, label: 'OS' };
    case 'purchase_receipt':
      return { to: `/purchasing/receipts/${movement.sourceId}`, label: 'Recebimento' };
    case 'stock_transfer':
      return { to: `/inventory/transfers/${movement.sourceId}`, label: 'Transferência' };
    case 'inventory_count':
      return { to: `/inventory/counts/${movement.sourceId}`, label: 'Inventário' };
    default:
      return null;
  }
}

export const reversible = (movement: Pick<StockMovement, 'sourceType' | 'reason'>) => movement.sourceType === 'manual' && movement.reason !== 'reversal';

export function MovementsPage() {
  const { can } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const users = useUserNames();
  const [params, setFilter] = useFilter();

  const columns = useMemo<ColumnDef<StockMovement>[]>(() => {
    const reverse = (movement: StockMovement) =>
      confirm({
        title: 'Estornar a movimentação?',
        description: `${movement.direction === 'in' ? 'Sai' : 'Entra'} ${formatQuantity(movement.quantity)} de ${movement.name} no ${movement.warehouseCode}.`,
        confirmLabel: 'Estornar',
        destructive: true,
        action: () =>
          api.post(`/stock/movements/${movement.id}/reverse`, {}).then(() => {
            queryClient.invalidateQueries({ predicate: (query) => String(query.queryKey[0]).startsWith('stock') });
            toast.success('Movimentação estornada.');
          }),
      });
    return [
      { id: 'occurredAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Data" />, cell: ({ row }) => formatDateTime(row.original.occurredAt), size: 125 },
      {
        id: 'name',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Produto" />,
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate font-medium text-foreground">{row.original.name}</div>
            <div className="text-xs text-muted-foreground">
              {row.original.sku} · {row.original.warehouseCode}
            </div>
            {row.original.lots?.length > 0 && (
              <div className="truncate text-xs text-muted-foreground" title={row.original.lots.map((lot) => `${lot.code} (${lot.quantity})`).join(', ')}>
                {row.original.lots.map((lot) => lot.code).join(', ')}
              </div>
            )}
          </div>
        ),
        size: 220,
      },
      {
        id: 'reason',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Motivo" />,
        cell: ({ row }) => {
          const link = sourceLink(row.original);
          return (
            <div className="min-w-0">
              <div className="flex items-center gap-1.5">
                {row.original.direction === 'in' ? <ArrowDownLeft className="size-4 text-green-600" /> : <ArrowUpRight className="size-4 text-red-600" />}
                {MOVEMENT_REASON[row.original.reason] ?? row.original.reason}
              </div>
              {link ? (
                <Link to={link.to} className="text-xs text-primary hover:underline" onClick={(event) => event.stopPropagation()}>
                  {link.label}
                </Link>
              ) : (
                row.original.notes && <div className="truncate text-xs text-muted-foreground">{row.original.notes}</div>
              )}
            </div>
          );
        },
        size: 170,
      },
      {
        id: 'quantity',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Quantidade" />,
        cell: ({ row }) => (
          <div className={row.original.direction === 'in' ? 'text-end font-medium text-green-600' : 'text-end font-medium text-red-600'}>
            {row.original.direction === 'in' ? '+' : '−'}
            {formatQuantity(row.original.quantity)}
          </div>
        ),
        size: 95,
        meta: { headerClassName: 'text-end' },
      },
      { id: 'balanceAfter', header: ({ column }) => <DataTableColumnHeader column={column} title="Saldo" />, cell: ({ row }) => <div className="text-end">{formatQuantity(row.original.balanceAfter)}</div>, size: 80, meta: { headerClassName: 'text-end' } },
      { id: 'unitCost', header: ({ column }) => <DataTableColumnHeader column={column} title="Custo" />, cell: ({ row }) => <div className="text-end">{row.original.unitCost === null ? '—' : formatMoney(row.original.unitCost)}</div>, size: 100, meta: { headerClassName: 'text-end' } },
      { id: 'createdBy', header: ({ column }) => <DataTableColumnHeader column={column} title="Por" />, cell: ({ row }) => <span className="text-sm">{(row.original.createdBy && users.get(row.original.createdBy)) || '—'}</span>, size: 120 },
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) =>
          can('stock.adjust') && reversible(row.original) ? (
            <Button variant="ghost" size="icon-sm" aria-label="Estornar" title="Estornar" onClick={() => reverse(row.original)}>
              <Undo2 />
            </Button>
          ) : null,
        size: 45,
      },
    ];
  }, [can, confirm, queryClient, users]);

  return (
    <div>
      <PageToolbar />
      <DataTable<StockMovement>
        resource="/stock/movements"
        columns={columns}
        search={false}
        toolbar={
          <>
            <WarehouseFilter value={params.get('warehouseId')} onChange={(value) => setFilter('warehouseId', value)} />
            <Select value={params.get('reason') ?? ALL} onValueChange={(value) => setFilter('reason', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-48" aria-label="Motivo">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Todos os motivos</SelectItem>
                {Object.entries(MOVEMENT_REASON).map(([value, label]) => (
                  <SelectItem key={value} value={value}>
                    {label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Input type="date" className="h-8 w-36" aria-label="De" value={params.get('dateFrom') ?? ''} onChange={(event) => setFilter('dateFrom', event.target.value || null)} />
            <Input type="date" className="h-8 w-36" aria-label="Até" value={params.get('dateTo') ?? ''} onChange={(event) => setFilter('dateTo', event.target.value || null)} />
          </>
        }
      />
    </div>
  );
}
