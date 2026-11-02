/** Compras > Pedidos de compra and Recebimentos (06 §5): the documents by status and supplier. */
import { useMemo } from 'react';
import { ColumnDef } from '@tanstack/react-table';
import { Plus } from 'lucide-react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { ORDER_STATUS, type PurchaseOrder, type PurchaseReceipt, RECEIPT_STATUS } from '@/api/purchases';
import { useAuth } from '@/auth/auth-context';
import { formatDate, formatMoney } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { DataGridColumnHeader } from '@/components/ui/data-grid-column-header';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { DataTable } from '@/components/erp/data-table';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';
import { PartnerName } from '@/api/stock';
import { PATH, type PurchaseKind, RESOURCE } from './purchase-form-page';

const ALL = '__all__';
type Row = PurchaseOrder & PurchaseReceipt;

export function PurchasesPage({ kind }: { kind: PurchaseKind }) {
  const navigate = useNavigate();
  const { can } = useAuth();
  const [params, setParams] = useSearchParams();
  const statuses: Record<string, string> = kind === 'order' ? ORDER_STATUS : RECEIPT_STATUS;

  const setFilter = (key: string, value: string | null) => {
    const copy = new URLSearchParams(params);
    if (value) copy.set(key, value);
    else copy.delete(key);
    copy.delete('page');
    setParams(copy);
  };

  const columns = useMemo<ColumnDef<Row>[]>(
    () => [
      {
        id: 'number',
        accessorKey: 'code',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Código" />,
        cell: ({ row }) => <span className="font-medium text-mono">{row.original.code}</span>,
        size: 120,
        enableSorting: true,
      },
      {
        id: kind === 'order' ? 'issueDate' : 'receivedAt',
        header: ({ column }) => <DataGridColumnHeader column={column} title={kind === 'order' ? 'Emissão' : 'Recebido em'} />,
        cell: ({ row }) => formatDate(kind === 'order' ? row.original.issueDate : row.original.receivedAt),
        size: 110,
        enableSorting: true,
      },
      {
        id: 'supplierId',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Fornecedor" />,
        cell: ({ row }) => <span className="truncate font-medium text-mono"><PartnerName id={row.original.supplierId} /></span>,
        size: 260,
        enableSorting: false,
      },
      kind === 'order'
        ? {
            id: 'expectedDate',
            accessorKey: 'expectedDate',
            header: ({ column }) => <DataGridColumnHeader column={column} title="Previsão" />,
            cell: ({ row }) => formatDate(row.original.expectedDate),
            size: 110,
            enableSorting: true,
          }
        : {
            id: 'invoiceNumber',
            accessorKey: 'invoiceNumber',
            header: ({ column }) => <DataGridColumnHeader column={column} title="Nota" />,
            cell: ({ row }) => row.original.invoiceNumber ?? '—',
            size: 110,
            enableSorting: false,
          },
      {
        id: 'total',
        accessorKey: 'total',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Total" />,
        cell: ({ row }) => <div className="text-end font-medium text-mono">{formatMoney(row.original.total)}</div>,
        size: 120,
        enableSorting: true,
        meta: { headerClassName: 'text-end' },
      },
      {
        id: 'status',
        accessorKey: 'status',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Situação" />,
        cell: ({ row }) => <StatusBadge status={row.original.status} label={statuses[row.original.status]} />,
        size: 150,
        enableSorting: true,
      },
    ],
    [kind, statuses],
  );

  const create = kind === 'order' ? can('purchase_orders.create') : can('purchase_receipts.create');
  return (
    <div className="container pb-5">
      <PageToolbar
        actions={
          create && (
            <Button asChild>
              <Link to={`${PATH[kind]}/new`}>
                <Plus /> {kind === 'order' ? 'Novo pedido' : 'Recebimento sem pedido'}
              </Link>
            </Button>
          )
        }
      />
      <DataTable<Row>
        resource={`/${RESOURCE[kind]}`}
        columns={columns}
        defaultSort="-number"
        searchPlaceholder={kind === 'order' ? 'Código ou observação' : 'Código, número ou chave da nota'}
        onRowClick={(row) => navigate(`${PATH[kind]}/${row.id}`)}
        toolbar={
          <Select value={params.get('status') ?? ALL} onValueChange={(value) => setFilter('status', value === ALL ? null : value)}>
            <SelectTrigger size="sm" className="w-44" aria-label="Situação">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ALL}>Todas as situações</SelectItem>
              {Object.entries(statuses).map(([value, label]) => (
                <SelectItem key={value} value={value}>
                  {label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        }
      />
    </div>
  );
}
