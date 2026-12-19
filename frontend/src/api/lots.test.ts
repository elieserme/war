import { describe, expect, test } from 'vitest';
import { documentPath, expirationState, lotLines, lotsBody, lotsMatch, lotsSummary, lotsTotal, serialsOf } from './lots';

describe('lots of an item', () => {
  test('the body drops empty lines and reads pt-BR quantities', () => {
    const lines = [
      { code: ' L1 ', quantity: '6,5', expirationDate: '2027-03-01', manufacturingDate: '' },
      { code: '', quantity: '3', expirationDate: '', manufacturingDate: '' },
      { code: 'L2', quantity: '', expirationDate: '', manufacturingDate: '' },
    ];
    expect(lotsBody(lines)).toEqual([
      { code: 'L1', quantity: '6.5', expirationDate: '2027-03-01', manufacturingDate: null },
      { code: 'L2', quantity: '1', expirationDate: null, manufacturingDate: null },
    ]);
    expect(lotsTotal(lines)).toBe(7.5);
    expect(lotsMatch(lines, '7,5')).toBe(true);
    expect(lotsMatch(lines, '8')).toBe(false);
  });

  test('a serial number is always one unit', () => {
    const lines = serialsOf('SN1\nSN2, SN3;SN1\n').map((code) => ({ code, quantity: '5', expirationDate: '', manufacturingDate: '' }));
    expect(lotsBody(lines, 'serial').map((lot) => lot.quantity)).toEqual(['1', '1', '1']);
    expect(lotsMatch(lines, '3', 'serial')).toBe(true);
    expect(lotsSummary(lotsBody(lines, 'serial'), 'serial')).toBe('SN1, SN2, SN3');
  });

  test('the lots of the API come back as lines', () => {
    const lines = lotLines([{ code: 'L1', quantity: '2.5', expirationDate: '2027-01-31', manufacturingDate: null }]);
    expect(lotsBody(lines)).toEqual([{ code: 'L1', quantity: '2.5', expirationDate: '2027-01-31', manufacturingDate: null }]);
    expect(lotsSummary([{ code: 'L1', quantity: '2.5' }])).toBe('L1 (2,5)');
  });
});

describe('expiration', () => {
  const now = new Date(2026, 11, 15);
  test('past, within 30 days and later', () => {
    expect(expirationState('2026-12-14', now)).toBe('expired');
    expect(expirationState('2026-12-15', now)).toBe('soon');
    expect(expirationState('2027-01-14', now)).toBe('soon');
    expect(expirationState('2027-02-20', now)).toBe('ok');
    expect(expirationState(null, now)).toBeNull();
  });
});

test('each movement links to its document', () => {
  expect(documentPath('purchase_receipt', 'r1')).toBe('/purchasing/receipts/r1');
  expect(documentPath('sales_order', 's1')).toBe('/sales/orders/s1');
  expect(documentPath('stock_adjustment', 'a1')).toBeNull();
  expect(documentPath('sales_order', null)).toBeNull();
});

test('preserves a manufacturing batch and expiry across serial input and editing', () => {
  const lines = ['S1', 'S2'].map(code => ({ code, batchCode: 'B1', quantity: '1', expirationDate: '2028-01-01', manufacturingDate: '' }));
  expect(lotLines(lotsBody(lines, 'serial'))).toEqual(lines);
});
