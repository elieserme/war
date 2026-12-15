/**
 * The features of TanStack Table the lists use, and its types bound to them (since v9 a table
 * says which features it has, and the types of its columns carry them): the pages import
 * ColumnDef and HeaderContext from here, not from the library.
 */
import { columnSizingFeature, columnVisibilityFeature, rowPaginationFeature, rowSortingFeature, tableFeatures } from '@tanstack/react-table';
import type { Column as TableColumn, ColumnDef as TableColumnDef, HeaderContext as TableHeaderContext, RowData } from '@tanstack/react-table';

export const features = tableFeatures({ columnSizingFeature, columnVisibilityFeature, rowPaginationFeature, rowSortingFeature });

export type Features = typeof features;
export type ColumnDef<TData extends RowData, TValue = unknown> = TableColumnDef<Features, TData, TValue>;
export type Column<TData extends RowData, TValue = unknown> = TableColumn<Features, TData, TValue>;
export type HeaderContext<TData extends RowData, TValue = unknown> = TableHeaderContext<Features, TData, TValue>;
export type { PaginationState, SortingState } from '@tanstack/react-table';
export type { RowData } from '@tanstack/react-table';
