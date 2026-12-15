/** Ordens de serviço > Lista (06 §5): the orders by status, priority, technician and period. */
import { useMemo } from 'react';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { Columns3, Plus } from '@/components/icons';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { PRIORITIES, PRIORITY_LABEL, PRIORITY_TONE, type ServiceOrder, STATUS_LABEL } from '@/api/service-orders';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { formatDate, formatDateTime, formatMoney } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { useUserNames } from '@/components/erp/audit-timeline';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';

const ALL = '__all__';

export function ServiceOrdersPage() {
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

  const columns = useMemo<ColumnDef<ServiceOrder>[]>(
    () => [
      {
        id: 'number',
        accessorKey: 'code',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Código" />,
        cell: ({ row }) => (
          <div className="space-y-1">
            <div className="font-medium text-foreground">{row.original.code}</div>
            <span className={cn('rounded px-1.5 py-0.5 text-[11px] font-medium', PRIORITY_TONE[row.original.priority])}>{PRIORITY_LABEL[row.original.priority]}</span>
          </div>
        ),
        size: 115,
        enableSorting: true,
      },
      {
        id: 'openedAt',
        accessorKey: 'openedAt',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Abertura" />,
        cell: ({ row }) => formatDate(row.original.openedAt),
        size: 100,
        enableSorting: true,
      },
      {
        id: 'contactName',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Cliente / problema" />,
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate font-medium text-foreground">{row.original.contactName ?? '—'}</div>
            <div className="truncate text-xs text-muted-foreground">{row.original.reportedIssue}</div>
          </div>
        ),
        size: 250,
        enableSorting: false,
      },
      {
        id: 'technicianId',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Técnico" />,
        cell: ({ row }) => <span className="text-sm">{(row.original.technicianId && users.get(row.original.technicianId)) || '—'}</span>,
        size: 140,
        enableSorting: false,
      },
      {
        id: 'promisedAt',
        accessorKey: 'promisedAt',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Prazo" />,
        cell: ({ row }) => <span className={cn(row.original.overdue && 'font-medium text-red-600')}>{row.original.promisedAt ? formatDateTime(row.original.promisedAt) : '—'}</span>,
        size: 145,
        enableSorting: true,
      },
      {
        id: 'total',
        accessorKey: 'total',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Total" />,
        cell: ({ row }) => <div className="text-end font-medium text-foreground">{formatMoney(row.original.total)}</div>,
        size: 110,
        enableSorting: true,
        meta: { headerClassName: 'text-end' },
      },
      {
        id: 'status',
        accessorKey: 'status',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />,
        cell: ({ row }) => <StatusBadge status={row.original.status} label={STATUS_LABEL[row.original.status]} />,
        size: 150,
        enableSorting: true,
      },
    ],
    [users],
  );

  return (
    <div>
      <PageToolbar
        actions={
          <>
            <Button asChild variant="outline">
              <Link to="/service-orders/board">
                <Columns3 /> Quadro
              </Link>
            </Button>
            {can('service_orders.create') && (
              <Button asChild>
                <Link to="/service-orders/new">
                  <Plus /> Nova OS
                </Link>
              </Button>
            )}
          </>
        }
      />
      <DataTable<ServiceOrder>
        resource="/service-orders"
        columns={columns}
        defaultSort="-number"
        searchPlaceholder="Código, cliente ou problema"
        onRowClick={(row) => navigate(`/service-orders/${row.id}`)}
        toolbar={
          <>
            <Select value={params.get('status') ?? ALL} onValueChange={(value) => setFilter('status', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-44" aria-label="Situação">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Todas as situações</SelectItem>
                {Object.entries(STATUS_LABEL).map(([value, label]) => (
                  <SelectItem key={value} value={value}>
                    {label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Select value={params.get('priority') ?? ALL} onValueChange={(value) => setFilter('priority', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-44" aria-label="Prioridade">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Todas as prioridades</SelectItem>
                {PRIORITIES.map((item) => (
                  <SelectItem key={item.value} value={item.value}>
                    {item.label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            {users.size > 0 && (
              <Select value={params.get('technicianId') ?? ALL} onValueChange={(value) => setFilter('technicianId', value === ALL ? null : value)}>
                <SelectTrigger size="sm" className="w-40" aria-label="Técnico">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>Todos os técnicos</SelectItem>
                  {[...users.entries()].map(([id, name]) => (
                    <SelectItem key={id} value={id}>
                      {name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            )}
          </>
        }
      />
    </div>
  );
}
