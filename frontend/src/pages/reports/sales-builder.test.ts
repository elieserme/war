import { formatCell, type ReportEntry } from '@/api/reports';
import { describe, expect, it } from 'vitest';
import { moveMetric, salesSelection } from './sales-builder';

const columns: ReportEntry['columns'] = [
  { key: 'netSales', label: 'Vendas líquidas', type: 'money', sum: false },
  { key: 'grossMargin', label: 'Margem bruta', type: 'percent', sum: false },
];
const values = {
  dateFrom: '2026-12-01',
  dateTo: '2026-12-19',
  storeId: 'shop',
};
describe('sales builder', () => {
  it('keeps the preview and download order and scope together', () => {
    const keys = moveMetric(['netSales', 'grossMargin'], 1, -1);
    const { selected, query } = salesSelection(values, keys, columns);
    expect(selected.map((column) => column.key)).toEqual(keys);
    expect(query).toEqual({ ...values, columns: 'grossMargin,netSales' });
    expect(formatCell(selected[0].type, '17.5000')).toBe('17,50%');
    expect(formatCell(selected[1].type, '400.00')).toContain('400,00');
    expect(formatCell(selected[1].type, '100.00')).toContain('100,00');
    expect(formatCell(selected[0].type, null)).toBe('—');
  });
  it('drops metrics outside the current catalog and rejects empty previews and inverted dates', () => {
    const basic = columns.slice(0, 1);
    expect(
      salesSelection(values, ['netSales', 'grossMargin'], basic).query.columns,
    ).toBe('netSales');
    expect(salesSelection(values, ['grossMargin'], basic).valid).toBe(false);
    expect(
      salesSelection({ ...values, dateTo: '2026-11-30' }, ['netSales'], basic)
        .valid,
    ).toBe(false);
  });
});
