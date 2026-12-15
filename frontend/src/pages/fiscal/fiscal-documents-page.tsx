/**
 * Notas fiscais (/fiscal/documents, 06 §5): the notas issued, newest first, by status, kind, source
 * and period; a row opens the nota with its actions (PDF, XML, e-mail, cancellation).
 */
import { useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { Link, useSearchParams } from 'react-router-dom';
import { DOCUMENT_STATUS_LABEL, documentTitle, type FiscalDocument, KIND_LABEL } from '@/api/fiscal';
import { formatDateTime, formatMoney } from '@/shared/format';
import { Input } from '@/components/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Sheet, SheetContent, SheetHeader, SheetTitle } from '@/components/ui/sheet';
import { DataTable, DataTableColumnHeader } from '@/components/erp/data-table';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { Ban } from '@/components/icons';
import { Button } from '@/components/ui/button';
import { DocumentBadge, FiscalDocumentDetail } from './fiscal-document-card';
import { InutilizationsSheet } from './inutilizations-sheet';

const ALL = '__all__';

export function FiscalDocumentsPage() {
  const queryClient = useQueryClient();
  const [params, setParams] = useSearchParams();
  const [open, setOpen] = useState<FiscalDocument | null>(null);
  const [inutilizations, setInutilizations] = useState(false);

  const setFilter = (key: string, value: string | null) => {
    const copy = new URLSearchParams(params);
    if (value) copy.set(key, value);
    else copy.delete(key);
    copy.delete('page');
    setParams(copy);
  };

  const columns = useMemo<ColumnDef<FiscalDocument>[]>(
    () => [
      {
        id: 'createdAt',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Emissão" />,
        cell: ({ row }) => formatDateTime(row.original.issuedAt ?? row.original.createdAt),
        size: 140,
      },
      {
        id: 'number',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Nota" />,
        cell: ({ row }) => (
          <div className="space-y-0.5">
            <div className="font-medium text-foreground">{documentTitle(row.original)}</div>
            {row.original.environment === 'homologacao' && <div className="text-xs text-muted-foreground">Homologação, sem valor fiscal</div>}
          </div>
        ),
        size: 200,
      },
      {
        id: 'source',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Origem" />,
        cell: ({ row }) => (
          <Link
            to={row.original.sourceType === 'service_order' ? `/service-orders/${row.original.sourceId}` : `/sales/orders/${row.original.sourceId}`}
            className="text-primary hover:underline"
            onClick={(event) => event.stopPropagation()}
          >
            {row.original.sourceCode}
          </Link>
        ),
        size: 120,
      },
      {
        id: 'customerName',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Cliente" />,
        cell: ({ row }) => <span className="block truncate">{row.original.customerName ?? '—'}</span>,
        size: 220,
      },
      {
        id: 'amount',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Valor" />,
        cell: ({ row }) => <div className="text-end font-medium text-foreground">{formatMoney(row.original.amount)}</div>,
        size: 110,
        meta: { headerClassName: 'text-end' },
      },
      {
        id: 'status',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />,
        cell: ({ row }) => <DocumentBadge document={row.original} />,
        size: 130,
      },
    ],
    [],
  );

  const changed = (next: FiscalDocument) => {
    setOpen(next);
    queryClient.invalidateQueries({ queryKey: ['fiscal-documents'] });
  };

  return (
    <div>
      <PageToolbar
        actions={
          <Button size="sm" variant="outline" onClick={() => setInutilizations(true)}>
            <Ban /> Inutilizar numeração
          </Button>
        }
      />
      <InutilizationsSheet open={inutilizations} onOpenChange={setInutilizations} />
      <DataTable<FiscalDocument>
        resource="/fiscal-documents"
        columns={columns}
        search={false}
        onRowClick={setOpen}
        toolbar={
          <>
            <Select value={params.get('status') ?? ALL} onValueChange={(value) => setFilter('status', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-44" aria-label="Situação">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Todas as situações</SelectItem>
                {Object.entries(DOCUMENT_STATUS_LABEL).map(([value, label]) => (
                  <SelectItem key={value} value={value}>
                    {label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Select value={params.get('kind') ?? ALL} onValueChange={(value) => setFilter('kind', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-36" aria-label="Tipo">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Todos os tipos</SelectItem>
                {Object.entries(KIND_LABEL).map(([value, label]) => (
                  <SelectItem key={value} value={value}>
                    {label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Input
              type="date"
              className="h-8 w-40"
              aria-label="De"
              value={params.get('from') ?? ''}
              onChange={(event) => setFilter('from', event.target.value || null)}
            />
            <Input type="date" className="h-8 w-40" aria-label="Até" value={params.get('to') ?? ''} onChange={(event) => setFilter('to', event.target.value || null)} />
          </>
        }
      />
      <Sheet open={!!open} onOpenChange={(value) => !value && setOpen(null)}>
        <SheetContent className="w-full overflow-y-auto sm:w-[460px] sm:max-w-none">
          <SheetHeader className="border-b">
            <SheetTitle>{open ? documentTitle(open) : ''}</SheetTitle>
          </SheetHeader>
          <div className="p-4">{open && <FiscalDocumentDetail document={open} onChange={changed} />}</div>
        </SheetContent>
      </Sheet>
    </div>
  );
}
