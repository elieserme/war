/** Cadastros > Clientes e fornecedores (06 §5): the list, with the new and trash buttons. */
import { useMemo } from 'react';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { Plus, Trash } from '@/components/icons';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '@/auth/auth-context';
import { Button } from '@/components/ui/button';
import { useT } from '@/i18n/i18n';
import { formatCnpj } from '@/shared/documents';
import { formatCpf, formatPhone } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group';
import { PageToolbar } from '@/layouts/app/components/page-header';

export interface PartnerRow {
  id: string;
  code?: string | null;
  personType: 'individual' | 'company';
  document?: string | null;
  name: string;
  tradeName?: string | null;
  email?: string | null;
  phone?: string | null;
  mobile?: string | null;
  isCustomer: boolean;
  isSupplier: boolean;
  active: boolean;
}

export const formatDocument = (row: Pick<PartnerRow, 'document' | 'personType'>) =>
  !row.document ? '—' : row.personType === 'individual' ? formatCpf(row.document) : formatCnpj(row.document);

type Kind = 'all' | 'customers' | 'suppliers';

const KIND_FILTER: Record<Kind, Record<string, string>> = {
  all: {},
  customers: { isCustomer: 'true' },
  suppliers: { isSupplier: 'true' },
};

export function PartnersPage() {
  const t = useT();
  const navigate = useNavigate();
  const { can } = useAuth();
  const [params, setParams] = useSearchParams();
  const kind: Kind = params.get('isCustomer') === 'true' ? 'customers' : params.get('isSupplier') === 'true' ? 'suppliers' : 'all';

  function setKind(next: Kind) {
    const copy = new URLSearchParams(params);
    copy.delete('isCustomer');
    copy.delete('isSupplier');
    copy.delete('page');
    for (const [key, value] of Object.entries(KIND_FILTER[next])) copy.set(key, value);
    setParams(copy);
  }

  const columns = useMemo<ColumnDef<PartnerRow>[]>(
    () => [
      {
        id: 'name',
        accessorKey: 'name',
        header: ({ column }) => <DataTableColumnHeader column={column} title={t('partners.name')} />,
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate font-medium text-foreground">{row.original.tradeName || row.original.name}</div>
            {row.original.tradeName && row.original.tradeName !== row.original.name && <div className="truncate text-xs text-muted-foreground">{row.original.name}</div>}
          </div>
        ),
        size: 260,
        enableSorting: true,
      },
      {
        id: 'document',
        accessorKey: 'document',
        header: ({ column }) => <DataTableColumnHeader column={column} title={t('partners.document')} />,
        cell: ({ row }) => <span className="whitespace-nowrap">{formatDocument(row.original)}</span>,
        size: 170,
        enableSorting: true,
      },
      {
        id: 'contact',
        header: ({ column }) => <DataTableColumnHeader column={column} title={t('partners.contact')} />,
        cell: ({ row }) => (
          <div className="min-w-0 text-sm">
            <div className="truncate">{row.original.email || '—'}</div>
            <div className="truncate text-xs text-muted-foreground">{formatPhone(row.original.mobile || row.original.phone)}</div>
          </div>
        ),
        size: 220,
        enableSorting: false,
      },
      {
        id: 'kind',
        header: ({ column }) => <DataTableColumnHeader column={column} title={t('partners.kind')} />,
        cell: ({ row }) => (
          <div className="flex flex-wrap gap-1">
            {row.original.isCustomer && (
              <Badge variant="primary">
                {t('partners.customer')}
              </Badge>
            )}
            {row.original.isSupplier && (
              <Badge variant="info">
                {t('partners.supplier')}
              </Badge>
            )}
          </div>
        ),
        size: 160,
        enableSorting: false,
      },
      {
        id: 'active',
        accessorKey: 'active',
        header: ({ column }) => <DataTableColumnHeader column={column} title={t('partners.status')} />,
        cell: ({ row }) => (
          <Badge variant={row.original.active ? 'success' : 'secondary'}>
            {row.original.active ? t('common.active') : t('common.inactive')}
          </Badge>
        ),
        size: 100,
        enableSorting: true,
      },
    ],
    [t],
  );

  return (
    <div>
      <PageToolbar
        actions={
          <>
            {can('partners.trash') && (
              <Button asChild variant="outline">
                <Link to="/registry/partners/trash">
                  <Trash /> Lixeira
                </Link>
              </Button>
            )}
            {can('partners.create') && (
              <Button asChild>
                <Link to="/registry/partners/new">
                  <Plus /> Novo
                </Link>
              </Button>
            )}
          </>
        }
      />
      <DataTable<PartnerRow>
        resource="/partners"
        columns={columns}
        defaultSort="name"
        searchPlaceholder={t('partners.search')}
        onRowClick={(row) => navigate(`/registry/partners/${row.id}`)}
        toolbar={
          <ToggleGroup type="single" variant="outline" size="sm" value={kind} onValueChange={(value) => value && setKind(value as Kind)}>
            <ToggleGroupItem value="all">{t('partners.all')}</ToggleGroupItem>
            <ToggleGroupItem value="customers">{t('partners.customers')}</ToggleGroupItem>
            <ToggleGroupItem value="suppliers">{t('partners.suppliers')}</ToggleGroupItem>
          </ToggleGroup>
        }
      />
    </div>
  );
}
