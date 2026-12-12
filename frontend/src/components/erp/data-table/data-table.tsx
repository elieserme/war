/**
 * The list of the ERP (06 §8): the table of the dashboard example of shadcn/ui (TanStack
 * Table), with the pagination, the sort and the search done by the API, and its state in the URL.
 */
import { ReactNode, useEffect, useMemo, useState } from 'react';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { ColumnDef, flexRender, getCoreRowModel, PaginationState, SortingState, useReactTable } from '@tanstack/react-table';
import { ChevronLeft, ChevronRight, ChevronsLeft, ChevronsRight, Download, LoaderCircle, Search, X } from '@/components/icons';
import { toast } from 'sonner';
import { useSearchParams } from 'react-router-dom';
import { api, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { useT } from '@/i18n/i18n';
import { cn } from '@/lib/utils';
import { Button } from '@/components/ui/button';
import { InputGroup, InputGroupAddon, InputGroupButton, InputGroupInput } from '@/components/ui/input-group';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { listQuery, readListState, SIZES, sortingToSort, sortToSorting, writeListState } from './url-state';
import { canExport, downloadExport } from './export';

export interface DataTableProps<T extends object> {
  /** The resource of the API ("/partners"). */
  resource: string;
  columns: ColumnDef<T>[];
  /** The sort when the URL has none ("name"). */
  defaultSort?: string;
  /** Fixed filters of the API, not in the URL. */
  baseFilters?: Record<string, string | string[]>;
  searchPlaceholder?: string;
  /** false: the resource has no ?q= (the search box is hidden). */
  search?: boolean;
  /** Filters and buttons beside the search. */
  toolbar?: ReactNode;
  onRowClick?: (row: T) => void;
  getRowId?: (row: T) => string;
}

export function DataTable<T extends object>({ resource, columns, defaultSort = '', baseFilters, searchPlaceholder, search = true, toolbar, onRowClick, getRowId }: DataTableProps<T>) {
  const t = useT();
  const { company } = useAuth();
  const [params, setParams] = useSearchParams();
  const state = useMemo(() => readListState(params, defaultSort), [params, defaultSort]);
  const [text, setText] = useState(state.q);

  // The URL changed (back/forward, a link): the search box follows
  useEffect(() => setText(state.q), [state.q]);

  // The search goes to the URL 300 ms after the user stops typing, on the first page
  useEffect(() => {
    if (text.trim() === state.q) return;
    const timer = setTimeout(() => setParams(writeListState({ ...state, q: text.trim(), page: 0 }, defaultSort), { replace: true }), 300);
    return () => clearTimeout(timer);
  }, [text, state, setParams, defaultSort]);

  const query = useQuery({
    queryKey: [resource.replace(/^\//, ''), company?.id, 'list', listQuery(state), baseFilters],
    queryFn: ({ signal }) => api.page<T>(resource, { ...listQuery(state), ...baseFilters }, signal),
    placeholderData: keepPreviousData,
  });

  const pagination: PaginationState = { pageIndex: state.page, pageSize: state.size };
  const sorting: SortingState = sortToSorting(state.sort);
  const total = query.data?.total ?? 0;
  const pages = Math.max(1, Math.ceil(total / state.size));

  const table = useReactTable({
    columns,
    data: query.data?.rows ?? [],
    pageCount: pages,
    getRowId: getRowId ?? ((row) => String((row as { id?: string }).id)),
    state: { pagination, sorting },
    manualPagination: true,
    manualSorting: true,
    enableSortingRemoval: true,
    onPaginationChange: (updater) => {
      const next = typeof updater === 'function' ? updater(pagination) : updater;
      setParams(writeListState({ ...state, page: next.pageSize !== state.size ? 0 : next.pageIndex, size: next.pageSize }, defaultSort));
    },
    onSortingChange: (updater) => {
      const next = typeof updater === 'function' ? updater(sorting) : updater;
      setParams(writeListState({ ...state, sort: sortingToSort(next), page: 0 }, defaultSort));
    },
    getCoreRowModel: getCoreRowModel(),
  });

  const [exporting, setExporting] = useState(false);
  const exportable = canExport(resource);
  const exportCsv = async () => {
    setExporting(true);
    try {
      await downloadExport(resource, { ...listQuery(state), ...baseFilters });
    } catch (error) {
      toast.error(errorMessage(error));
    } finally {
      setExporting(false);
    }
  };

  const rows = table.getRowModel().rows;
  const empty = query.isError ? errorMessage(query.error) : state.q || Object.keys(state.filters).length ? t('table.noMatch') : t('table.empty');
  const from = total === 0 ? 0 : state.page * state.size + 1;
  const to = Math.min(total, (state.page + 1) * state.size);

  return (
    <div className="flex flex-col gap-4">
      {(search || toolbar || exportable) && (
        <div className="flex flex-wrap items-center justify-between gap-2.5">
          {search && (
            <InputGroup className="w-full sm:w-72">
              <InputGroupAddon>
                <Search />
              </InputGroupAddon>
              <InputGroupInput value={text} onChange={(event) => setText(event.target.value)} placeholder={searchPlaceholder ?? t('table.search')} aria-label={t('table.search')} />
              {text && (
                <InputGroupAddon align="inline-end">
                  <InputGroupButton size="icon-xs" onClick={() => setText('')} aria-label={t('table.clear')}>
                    <X />
                  </InputGroupButton>
                </InputGroupAddon>
              )}
            </InputGroup>
          )}
          {(toolbar || exportable) && (
            <div className="flex flex-wrap items-center gap-2.5">
              {toolbar}
              {exportable && (
                <Button type="button" variant="outline" size="sm" onClick={exportCsv} disabled={exporting || total === 0} title="Exporta a lista filtrada, todas as páginas">
                  {exporting ? <LoaderCircle className="animate-spin" /> : <Download />} Exportar CSV
                </Button>
              )}
            </div>
          )}
        </div>
      )}

      <div className="overflow-hidden rounded-lg border">
        <Table className="table-fixed" style={{ minWidth: table.getTotalSize() }}>
          <TableHeader className="bg-muted">
            {table.getHeaderGroups().map((group) => (
              <TableRow key={group.id}>
                {group.headers.map((header) => (
                  <TableHead key={header.id} style={{ width: header.getSize() }} className={cn('text-muted-foreground', header.column.columnDef.meta?.headerClassName)}>
                    {header.isPlaceholder ? null : flexRender(header.column.columnDef.header, header.getContext())}
                  </TableHead>
                ))}
              </TableRow>
            ))}
          </TableHeader>
          <TableBody>
            {query.isLoading ? (
              Array.from({ length: 5 }, (_, index) => (
                <TableRow key={index} aria-label={t('table.loading')}>
                  {table.getVisibleLeafColumns().map((column) => (
                    <TableCell key={column.id}>
                      <Skeleton className="h-4 w-full max-w-32" />
                    </TableCell>
                  ))}
                </TableRow>
              ))
            ) : rows.length ? (
              rows.map((row) => (
                <TableRow key={row.id} onClick={onRowClick ? () => onRowClick(row.original) : undefined} className={cn(onRowClick && 'cursor-pointer')}>
                  {row.getVisibleCells().map((cell) => (
                    <TableCell key={cell.id} className={cn('truncate', cell.column.columnDef.meta?.cellClassName)}>
                      {flexRender(cell.column.columnDef.cell, cell.getContext())}
                    </TableCell>
                  ))}
                </TableRow>
              ))
            ) : (
              <TableRow>
                <TableCell colSpan={columns.length} className="h-24 text-center whitespace-normal text-muted-foreground">
                  {empty}
                </TableCell>
              </TableRow>
            )}
          </TableBody>
        </Table>
      </div>

      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="text-sm text-muted-foreground">{t('table.info', { from, to, count: total })}</div>
        <div className="flex items-center gap-6 lg:gap-8">
          <div className="hidden items-center gap-2 sm:flex">
            <Label htmlFor="rows-per-page" className="text-sm font-medium">
              {t('table.show')}
            </Label>
            <Select value={String(state.size)} onValueChange={(value) => table.setPageSize(Number(value))}>
              <SelectTrigger size="sm" className="w-20" id="rows-per-page">
                <SelectValue />
              </SelectTrigger>
              <SelectContent side="top">
                {SIZES.map((size) => (
                  <SelectItem key={size} value={String(size)}>
                    {size}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="text-sm font-medium">{t('table.page', { page: state.page + 1, pages })}</div>
          <div className="flex items-center gap-2">
            <Button variant="outline" size="icon-sm" className="hidden lg:flex" onClick={() => table.setPageIndex(0)} disabled={!table.getCanPreviousPage()} aria-label={t('table.first')}>
              <ChevronsLeft />
            </Button>
            <Button variant="outline" size="icon-sm" onClick={() => table.previousPage()} disabled={!table.getCanPreviousPage()} aria-label={t('table.previous')}>
              <ChevronLeft />
            </Button>
            <Button variant="outline" size="icon-sm" onClick={() => table.nextPage()} disabled={!table.getCanNextPage()} aria-label={t('table.next')}>
              <ChevronRight />
            </Button>
            <Button variant="outline" size="icon-sm" className="hidden lg:flex" onClick={() => table.setPageIndex(pages - 1)} disabled={!table.getCanNextPage()} aria-label={t('table.last')}>
              <ChevronsRight />
            </Button>
          </div>
        </div>
      </div>
    </div>
  );
}
