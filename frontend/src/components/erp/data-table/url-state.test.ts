import { describe, expect, it } from 'vitest';
import { listQuery, readListState, sortingToSort, sortToSorting, writeListState } from './url-state';

describe('list state in the URL', () => {
  it('reads defaults from an empty URL', () => {
    expect(readListState(new URLSearchParams(), 'name')).toEqual({ page: 0, size: 20, sort: 'name', q: '', filters: {} });
  });
  it('reads the page, size, sort, search and filters', () => {
    const state = readListState(new URLSearchParams('page=2&size=50&sort=-createdAt&q=ana&isCustomer=true&name:contains=x'));
    expect(state).toEqual({ page: 2, size: 50, sort: '-createdAt', q: 'ana', filters: { isCustomer: 'true', 'name:contains': 'x' } });
    expect(listQuery(state)).toEqual({ isCustomer: 'true', 'name:contains': 'x', q: 'ana', sort: '-createdAt', page: 2, size: 50 });
  });
  it('ignores an invalid page and size', () => {
    const state = readListState(new URLSearchParams('page=-1&size=7'));
    expect([state.page, state.size]).toEqual([0, 20]);
  });
  it('writes a clean URL (no defaults) and round-trips', () => {
    expect(writeListState(readListState(new URLSearchParams(), 'name'), 'name').toString()).toBe('');
    const params = new URLSearchParams('q=ana&isSupplier=true&sort=-name&page=3&size=50');
    expect(writeListState(readListState(params, 'name'), 'name').toString()).toBe(params.toString());
  });
  it('converts the sort of the API and of the table', () => {
    expect(sortToSorting('name,-createdAt')).toEqual([
      { id: 'name', desc: false },
      { id: 'createdAt', desc: true },
    ]);
    expect(sortingToSort([{ id: 'name', desc: true }])).toBe('-name');
  });
});
