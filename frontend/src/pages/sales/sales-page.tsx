/**
 * Vendas > Pedidos and Orçamentos (06 §5): the orders by status, period and customer. The quotes
 * page is the same list with the quotes (and the expired ones) only.
 */
import { useMemo } from 'react';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { AlertTriangle, Monitor, Plus } from '@/components/icons';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { CHANNELS, SALES_STATUS, type SalesOrder, type SalesStatus } from '@/api/sales';
import { useAuth } from '@/auth/auth-context';
import { formatDate, formatMoney } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Input } from '@/components/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { useUserNames } from '@/components/erp/audit-timeline';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';

const ALL = '__all__';
const ORDER_STATUSES: SalesStatus[] = ['draft', 'confirmed', 'completed', 'cancelled'];
const QUOTE_STATUSES: SalesStatus[] = ['quote', 'expired'];

export function SalesPage({ quotes = false }: { quotes?: boolean }) {
  const navigate = useNavigate();
  const { can } = useAuth();
  const [params, setParams] = useSearchParams();
  const users = useUserNames();

  const setFilter = (key: string, value: string | null) => {
    const copy = new URLSearchParams(params);
    if (value) copy.set(key, value);
    else copy.delete(key);
    copy.delete('page');
    setParams(copy);
  };

  const columns = useMemo<ColumnDef<SalesOrder>[]>(
    () => [
      {
        id: 'number',
        accessorKey: 'code',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Código" />,
        cell: ({ row }) => (
          <span className="flex items-center gap-2 font-medium text-foreground">
            {row.original.code}
            {row.original.stockReview && (
              <Badge variant="outline" className="border-amber-500/50 text-amber-600" title="Feita offline com mais estoque do que havia">
                Revisar
              </Badge>
            )}
          </span>
        ),
        size: 120,
        enableSorting: true,
      },
      {
        id: 'issueDate',
        accessorKey: 'issueDate',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Data" />,
        cell: ({ row }) => formatDate(row.original.issueDate),
        size: 100,
        enableSorting: true,
      },
      {
        id: 'customerName',
        accessorKey: 'customerName',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Cliente" />,
        cell: ({ row }) => <span className="truncate">{row.original.customerName ?? <span className="text-muted-foreground">Consumidor final</span>}</span>,
        size: 220,
        enableSorting: true,
      },
      {
        id: 'sellerId',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Vendedor" />,
        cell: ({ row }) => <span className="text-sm">{(row.original.sellerId && users.get(row.original.sellerId)) || '—'}</span>,
        size: 140,
        enableSorting: false,
      },
      {
        id: 'channel',
        accessorKey: 'channel',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Canal" />,
        cell: ({ row }) => CHANNELS[row.original.channel] ?? row.original.channel,
        size: 100,
        enableSorting: true,
      },
      {
        id: quotes ? 'validUntil' : 'total',
        accessorKey: quotes ? 'validUntil' : 'total',
        header: ({ column }) => <DataTableColumnHeader column={column} title={quotes ? 'Validade' : 'Total'} />,
        cell: ({ row }) => (quotes ? formatDate(row.original.validUntil) : <div className="text-end font-medium text-foreground">{formatMoney(row.original.total)}</div>),
        size: 120,
        enableSorting: true,
        meta: quotes ? undefined : { headerClassName: 'text-end' },
      },
      ...(quotes
        ? [
            {
              id: 'total',
              accessorKey: 'total',
              header: ({ column }) => <DataTableColumnHeader column={column} title="Total" />,
              cell: ({ row }) => <div className="text-end font-medium text-foreground">{formatMoney(row.original.total)}</div>,
              size: 120,
              enableSorting: true,
              meta: { headerClassName: 'text-end' },
            } satisfies ColumnDef<SalesOrder>,
          ]
        : []),
      {
        id: 'status',
        accessorKey: 'status',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />,
        cell: ({ row }) => <StatusBadge status={row.original.status} label={SALES_STATUS[row.original.status]} />,
        size: 120,
        enableSorting: true,
      },
    ],
    [users, quotes],
  );

  const statuses = quotes ? QUOTE_STATUSES : ORDER_STATUSES;
  const base = useMemo(() => ({ 'status:in': statuses }), [statuses]);

  return (
    <div>
      <PageToolbar
        actions={
          can('sales.create') && (
            <>
              {!quotes && (
                <Button asChild variant="outline">
                  <Link to="/pos">
                    <Monitor /> PDV
                  </Link>
                </Button>
              )}
              <Button asChild>
                <Link to={quotes ? '/sales/new?type=quote' : '/sales/new'}>
                  <Plus /> {quotes ? 'Novo orçamento' : 'Nova venda'}
                </Link>
              </Button>
            </>
          )
        }
      />
      <DataTable<SalesOrder>
        resource="/sales-orders"
        columns={columns}
        defaultSort="-number"
        baseFilters={base}
        searchPlaceholder="Código, cliente ou CPF/CNPJ"
        onRowClick={(row) => navigate(`/sales/orders/${row.id}`)}
        toolbar={
          <>
            <Select value={params.get('status') ?? ALL} onValueChange={(value) => setFilter('status', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-40" aria-label="Situação">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Todas as situações</SelectItem>
                {statuses.map((status) => (
                  <SelectItem key={status} value={status}>
                    {SALES_STATUS[status]}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Input
              type="date"
              className="h-8 w-36"
              aria-label="De"
              value={params.get('issueDate:gte') ?? ''}
              onChange={(event) => setFilter('issueDate:gte', event.target.value || null)}
            />
            <Input
              type="date"
              className="h-8 w-36"
              aria-label="Até"
              value={params.get('issueDate:lte') ?? ''}
              onChange={(event) => setFilter('issueDate:lte', event.target.value || null)}
            />
            {!quotes && (
              <Button
                type="button"
                size="sm"
                variant={params.get('stockReview') === 'true' ? 'secondary' : 'outline'}
                aria-pressed={params.get('stockReview') === 'true'}
                onClick={() => setFilter('stockReview', params.get('stockReview') === 'true' ? null : 'true')}
              >
                <AlertTriangle /> Para revisar
              </Button>
            )}
          </>
        }
      />
    </div>
  );
}
