/**
 * Financeiro > Contas a receber and Contas a pagar (06 §5): the installments by status, due date
 * and overdue, with the settlement of each one; a click opens the title.
 */
import { useMemo, useState } from 'react';
import { ColumnDef } from '@tanstack/react-table';
import { HandCoins, Plus } from 'lucide-react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { INSTALLMENT_STATUS, type InstallmentView, type TitleKind } from '@/api/finance';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { formatDate, formatMoney, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { DataGridColumnHeader } from '@/components/ui/data-grid-column-header';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { DataTable } from '@/components/erp/data-table';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';
import { type Settleable, settleableOf, SettleDialog } from './settle-dialog';

const ALL = '__all__';
/** Open and partial: what is still to receive or pay. */
const PENDING = '__pending__';

export function InstallmentsPage({ kind }: { kind: TitleKind }) {
  const navigate = useNavigate();
  const { can } = useAuth();
  const [params, setParams] = useSearchParams();
  const [settling, setSettling] = useState<Settleable | null>(null);
  const status = params.get('status') ?? PENDING;

  const setFilter = (key: string, value: string | null) => {
    const copy = new URLSearchParams(params);
    if (value) copy.set(key, value);
    else copy.delete(key);
    copy.delete('page');
    setParams(copy);
  };

  const columns = useMemo<ColumnDef<InstallmentView>[]>(
    () => [
      {
        id: 'dueDate',
        accessorKey: 'dueDate',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Vencimento" />,
        cell: ({ row }) => <span className={cn(row.original.overdue && 'font-medium text-red-600')}>{formatDate(row.original.dueDate)}</span>,
        size: 110,
      },
      {
        id: 'description',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Descrição" />,
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate font-medium text-mono">{row.original.description}</div>
            <div className="truncate text-xs text-muted-foreground">
              {row.original.titleCode} · parcela {row.original.installmentNumber}/{row.original.installmentsCount}
            </div>
          </div>
        ),
        size: 230,
      },
      {
        id: 'partnerName',
        header: ({ column }) => <DataGridColumnHeader column={column} title={kind === 'receivable' ? 'Cliente' : 'Fornecedor'} />,
        cell: ({ row }) => <span className="truncate">{row.original.partnerName ?? '—'}</span>,
        size: 170,
      },
      {
        id: 'amount',
        accessorKey: 'amount',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Valor" />,
        cell: ({ row }) => <div className="text-end">{formatMoney(row.original.amount)}</div>,
        size: 110,
        meta: { headerClassName: 'text-end' },
      },
      {
        id: 'remaining',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Em aberto" />,
        cell: ({ row }) => <div className="text-end font-medium text-mono">{toNumber(row.original.remaining) > 0 ? formatMoney(row.original.remaining) : '—'}</div>,
        size: 110,
        meta: { headerClassName: 'text-end' },
      },
      {
        id: 'status',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Situação" />,
        cell: ({ row }) => <StatusBadge status={row.original.overdue ? 'overdue' : row.original.status} label={row.original.overdue ? 'Vencida' : INSTALLMENT_STATUS[row.original.status]} />,
        size: 120,
      },
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) =>
          can('financial_titles.settle') && (row.original.status === 'open' || row.original.status === 'partial') ? (
            <Button
              size="sm"
              variant="outline"
              onClick={(event) => {
                event.stopPropagation();
                setSettling(settleableOf(row.original));
              }}
            >
              <HandCoins /> {kind === 'receivable' ? 'Receber' : 'Pagar'}
            </Button>
          ) : null,
        size: 110,
      },
    ],
    [kind, can],
  );

  const baseFilters = useMemo<Record<string, string | string[]>>(
    () => ({ kind, ...(status === PENDING ? { status: ['open', 'partial'] } : status === ALL ? {} : { status }) }),
    [kind, status],
  );

  return (
    <div className="container pb-5">
      <PageToolbar
        actions={
          can('financial_titles.create') && (
            <Button asChild>
              <Link to={`/finance/titles/new?kind=${kind}`}>
                <Plus /> {kind === 'receivable' ? 'Nova conta a receber' : 'Nova conta a pagar'}
              </Link>
            </Button>
          )
        }
      />
      <DataTable<InstallmentView>
        key={kind}
        resource="/financial-installments"
        columns={columns}
        baseFilters={baseFilters}
        searchPlaceholder="Descrição, código ou documento"
        onRowClick={(row) => navigate(`/finance/titles/${row.titleId}`)}
        toolbar={
          <>
            <Select value={status} onValueChange={(value) => setFilter('status', value === PENDING ? null : value)}>
              <SelectTrigger size="sm" className="w-40" aria-label="Situação">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={PENDING}>A {kind === 'receivable' ? 'receber' : 'pagar'}</SelectItem>
                <SelectItem value="paid">{INSTALLMENT_STATUS.paid}s</SelectItem>
                <SelectItem value="cancelled">{INSTALLMENT_STATUS.cancelled}s</SelectItem>
                <SelectItem value={ALL}>Todas</SelectItem>
              </SelectContent>
            </Select>
            <Input type="date" className="h-8 w-36" aria-label="Vence de" value={params.get('dueFrom') ?? ''} onChange={(event) => setFilter('dueFrom', event.target.value || null)} />
            <Input type="date" className="h-8 w-36" aria-label="Vence até" value={params.get('dueTo') ?? ''} onChange={(event) => setFilter('dueTo', event.target.value || null)} />
            <div className="flex items-center gap-2">
              <Switch id="overdue" checked={params.get('overdue') === 'true'} onCheckedChange={(value) => setFilter('overdue', value ? 'true' : null)} />
              <Label htmlFor="overdue" className="text-sm font-normal">
                Vencidas
              </Label>
            </div>
          </>
        }
      />
      <SettleDialog target={settling} onOpenChange={(open) => !open && setSettling(null)} />
    </div>
  );
}
