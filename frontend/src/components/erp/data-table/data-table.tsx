/**
 * The list of the ERP (06 §8): the data-grid of the template with the pagination, the sort
 * and the search done by the API, and its state in the URL.
 */
import { ReactNode, useEffect, useMemo, useState } from 'react';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { ColumnDef, getCoreRowModel, PaginationState, SortingState, useReactTable } from '@tanstack/react-table';
import { Search, X } from 'lucide-react';
import { useSearchParams } from 'react-router-dom';
import { api } from '@/api/client';
import { errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { useT } from '@/i18n/i18n';
import { Card, CardFooter, CardHeader, CardTable, CardToolbar } from '@/components/ui/card';
import { DataGrid } from '@/components/ui/data-grid';
import { DataGridPagination } from '@/components/ui/data-grid-pagination';
import { DataGridTable } from '@/components/ui/data-grid-table';
import { Input, InputWrapper } from '@/components/ui/input';
import { ScrollArea, ScrollBar } from '@/components/ui/scroll-area';
import { Button } from '@/components/ui/button';
import { listQuery, readListState, SIZES, sortingToSort, sortToSorting, writeListState } from './url-state';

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

  const table = useReactTable({
    columns,
    data: query.data?.rows ?? [],
    pageCount: Math.max(1, Math.ceil(total / state.size)),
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

  return (
    <DataGrid
      table={table}
      recordCount={total}
      isLoading={query.isLoading}
      onRowClick={onRowClick}
      emptyMessage={query.isError ? errorMessage(query.error) : state.q || Object.keys(state.filters).length ? t('table.noMatch') : t('table.empty')}
      loadingMessage={t('table.loading')}
      tableLayout={{ headerBackground: true, headerBorder: true, rowBorder: true, cellBorder: false, width: 'fixed' }}
    >
      <Card>
        {(search || toolbar) && <CardHeader className="flex-wrap gap-2.5 py-4">
          {search && <InputWrapper className="w-full sm:w-72">
            <Search />
            <Input value={text} onChange={(event) => setText(event.target.value)} placeholder={searchPlaceholder ?? t('table.search')} aria-label={t('table.search')} />
            {text && (
              <Button variant="dim" mode="icon" size="sm" className="-me-1.5 size-6" onClick={() => setText('')} aria-label={t('table.clear')}>
                <X />
              </Button>
            )}
          </InputWrapper>}
          {toolbar && <CardToolbar className="flex-wrap">{toolbar}</CardToolbar>}
        </CardHeader>}
        <CardTable>
          <ScrollArea>
            <DataGridTable />
            <ScrollBar orientation="horizontal" />
          </ScrollArea>
        </CardTable>
        <CardFooter>
          <DataGridPagination sizes={SIZES} sizesLabel={t('table.show')} sizesDescription={t('table.perPage')} info={t('table.info')} />
        </CardFooter>
      </Card>
    </DataGrid>
  );
}
