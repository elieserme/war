import { describe, expect, it } from 'vitest';
import { canExport, exportQuery } from './export';

describe('list export', () => {
  it('knows the resources of the generic CRUD', () => {
    expect(canExport('/products')).toBe(true);
    expect(canExport('sales-orders')).toBe(true);
    expect(canExport('/users')).toBe(false);
    expect(canExport('/support/tickets')).toBe(false);
  });
  it('drops the page and asks for CSV', () => {
    expect(exportQuery({ q: 'cabo', sort: 'name', page: 3, size: 50, active: 'true' })).toEqual({ q: 'cabo', sort: 'name', active: 'true', format: 'csv' });
  });
});
