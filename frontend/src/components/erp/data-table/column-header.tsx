import type { RowData, TableFeatures } from '@tanstack/react-table';
import type { Column } from './table';
import { ArrowDown, ArrowUp, ChevronsUpDown } from '@/components/icons';
import { cn } from '@/lib/utils';
import { Button } from '@/components/ui/button';

declare module '@tanstack/react-table' {
  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  interface ColumnMeta<TFeatures extends TableFeatures, TData extends RowData, TValue> {
    /** Classes of the head cell ("text-end" for the numbers). */
    headerClassName?: string;
    /** Classes of the body cells. */
    cellClassName?: string;
  }
}

/** The title of a column; a click sorts by it (ascending, descending, none). */
export function DataTableColumnHeader<TData extends RowData, TValue>({ column, title, className }: { column: Column<TData, TValue>; title: string; className?: string }) {
  const end = column.columnDef.meta?.headerClassName?.includes('text-end');
  if (!column.getCanSort()) {
    return <span className={cn('block', end && 'text-end', className)}>{title}</span>;
  }
  const sorted = column.getIsSorted();
  const Icon = sorted === 'asc' ? ArrowUp : sorted === 'desc' ? ArrowDown : ChevronsUpDown;
  return (
    <div className={cn('flex', end && 'justify-end', className)}>
      <Button
        type="button"
        variant="ghost"
        size="sm"
        className={cn('-mx-2.5 h-8 gap-1 px-2.5 font-medium text-muted-foreground hover:text-foreground data-[sorted=true]:text-foreground', end && 'flex-row-reverse')}
        data-sorted={!!sorted}
        onClick={column.getToggleSortingHandler()}
      >
        {title}
        <Icon className={cn('size-3.5', !sorted && 'opacity-50')} />
      </Button>
    </div>
  );
}
