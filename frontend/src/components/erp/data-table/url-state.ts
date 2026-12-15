/**
 * The state of a list in the URL (06 §8: page, size, sort, q and filters), so a list can be
 * shared, reloaded and gone back to. page is 0-based like the API (02 §8.1).
 */
import type { SortingState } from '@/components/erp/data-table/table';

export const DEFAULT_SIZE = 20;
export const SIZES = [10, 20, 50, 100];

export interface ListState {
  page: number;
  size: number;
  /** The sort of the API: "name,-createdAt". */
  sort: string;
  q: string;
  /** The other params of the URL: the filters of the API (campo or campo:operador). */
  filters: Record<string, string>;
}

const OWN = new Set(['page', 'size', 'sort', 'q']);

export function readListState(params: URLSearchParams, defaultSort = ''): ListState {
  const page = Number(params.get('page'));
  const size = Number(params.get('size'));
  const filters: Record<string, string> = {};
  params.forEach((value, key) => {
    if (!OWN.has(key) && value !== '') filters[key] = value;
  });
  return {
    page: Number.isInteger(page) && page > 0 ? page : 0,
    size: SIZES.includes(size) ? size : DEFAULT_SIZE,
    sort: params.get('sort') ?? defaultSort,
    q: params.get('q') ?? '',
    filters,
  };
}

/** The URL of a state, without the defaults (a clean URL for the first page). */
export function writeListState(state: ListState, defaultSort = ''): URLSearchParams {
  const params = new URLSearchParams();
  if (state.q) params.set('q', state.q);
  for (const [key, value] of Object.entries(state.filters)) if (value !== '') params.set(key, value);
  if (state.sort && state.sort !== defaultSort) params.set('sort', state.sort);
  if (state.page > 0) params.set('page', String(state.page));
  if (state.size !== DEFAULT_SIZE) params.set('size', String(state.size));
  return params;
}

/** The query of the API for a state. */
export function listQuery(state: ListState): Record<string, string | number> {
  return { ...state.filters, ...(state.q ? { q: state.q } : {}), ...(state.sort ? { sort: state.sort } : {}), page: state.page, size: state.size };
}

export const sortToSorting = (sort: string): SortingState =>
  sort
    .split(',')
    .filter(Boolean)
    .map((field) => (field.startsWith('-') ? { id: field.slice(1), desc: true } : { id: field, desc: false }));

export const sortingToSort = (sorting: SortingState): string => sorting.map((item) => (item.desc ? `-${item.id}` : item.id)).join(',');
