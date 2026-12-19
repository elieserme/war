import { describe, expect, it } from 'vitest';
import { defaultOf, fileNameOf, filtersOf, filtersToUrl, formatCell, missingRequired, type ReportParam, reportQuery, valueLabel, withGroups } from '@/api/reports';
import { reportToday as today } from '@/api/report-calendar';
import { deviceOf } from '@/pages/account/account-pages';
import { accountBody } from '@/pages/registry/finance-registers';

const param = (name: string, type: ReportParam['type'], extra: Partial<ReportParam> = {}): ReportParam => ({ name, label: name, type, required: false, defaultValue: null, values: null, ...extra });

describe('reports', () => {
  const params = [param('dateFrom', 'date', { required: true }), param('dateTo', 'date', { required: true }), param('groupBy', 'enum', { defaultValue: 'day', values: ['day', 'product'] }), param('storeId', 'uuid')];

  it('the defaults: the month so far for the period, the catalog default for the rest', () => {
    expect(defaultOf(params[0])).toBe(`${today().slice(0, 8)}01`);
    expect(defaultOf(params[1])).toBe(today());
    expect(defaultOf(params[2])).toBe('day');
    expect(defaultOf(params[3])).toBe('');
    expect(defaultOf(param('month', 'month'))).toBe(today().slice(0, 7));
    expect(defaultOf(param('dateFrom', 'date'))).toBe('');
  });

  it('the URL over the defaults, and back with only what differs', () => {
    const values = filtersOf(params, new URLSearchParams('dateFrom=2026-10-01&storeId=s1'));
    expect(values).toEqual({ dateFrom: '2026-10-01', dateTo: today(), groupBy: 'day', storeId: 's1' });
    expect(filtersToUrl(params, values).toString()).toBe('dateFrom=2026-10-01&storeId=s1');
    expect(reportQuery({ ...values, storeId: '' })).toEqual({ dateFrom: '2026-10-01', dateTo: today(), groupBy: 'day' });
    expect(missingRequired(params, { ...values, dateTo: '' })).toEqual(['dateTo']);
  });

  it('labels, cells and groups', () => {
    expect(valueLabel('sales', 'groupBy', 'payment_method')).toBe('Forma de pagamento');
    expect(valueLabel('financial-titles', 'status', 'partial')).toBe('Pago em parte');
    expect(valueLabel('x', 'y', 'z')).toBe('z');
    expect(formatCell('money', '1234.5')).toMatch(/R\$\s1\.234,50/);
    expect(formatCell('percent', '12.5')).toBe('12,50%');
    expect(formatCell('text', null)).toBe('—');
    const lines = withGroups([{ group: 'A', x: 1 }, { group: 'A', x: 2 }, { group: 'B', x: 3 }]);
    expect(lines.map((line) => (line.kind === 'group' ? `#${line.title}` : String(line.row.x)))).toEqual(['#A', '1', '2', '#B', '3']);
    expect(withGroups([{ x: 1 }])).toHaveLength(1);
    expect(fileNameOf('attachment; filename="lista-de-precos-2026-11-02.pdf"', 'x.pdf')).toBe('lista-de-precos-2026-11-02.pdf');
    expect(fileNameOf(null, 'x.pdf')).toBe('x.pdf');
  });
});

describe('account and registers', () => {
  it('the device of a session', () => {
    expect(deviceOf('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36')).toEqual({ label: 'Chrome no Windows', mobile: false });
    expect(deviceOf('Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1')).toEqual({ label: 'Safari no iOS', mobile: true });
    expect(deviceOf('node')).toEqual({ label: 'node', mobile: false });
    expect(deviceOf(null).label).toBe('Aparelho desconhecido');
  });

  it('the body of a financial account', () => {
    const body = accountBody({ name: ' Banco X ', kind: 'checking', storeId: '', bankCode: '341', bankName: 'Itaú', agency: '', accountNumber: '123-4', pixKey: '', openingBalance: '1.500,00', openingDate: '2026-11-01', color: '', active: true });
    expect(body).toEqual({ name: 'Banco X', kind: 'checking', storeId: null, bankCode: '341', bankName: 'Itaú', agency: null, accountNumber: '123-4', pixKey: null, openingBalance: '1500.00', openingDate: '2026-11-01', color: null, active: true });
  });
});
