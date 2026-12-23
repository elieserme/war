import { describe, expect, it } from 'vitest';
import { outstanding, installmentsGap, moneyInput, reversibleTransaction, settlementTotal, titleSource } from '@/api/finance';
import { settlementBody } from './settle-dialog';
import { closingDifference } from './cash-page';
import { emptyTitle, titleBody } from './title-form-page';

describe('finance', () => {
  it('deducts credits once and links supplier refunds to the receipt', () => {
    expect(outstanding('50', '30', { creditedAmount: '15' })).toBe(5);
    expect(outstanding('50', '30', { creditedAmount: '20', remaining: '0.00' })).toBe(0);
    expect(titleSource({ sourceType: 'purchase_return', sourceId: 'dev', originalReceiptId: 'rec' })?.to).toBe('/purchasing/receipts/rec');
    expect(titleSource({ sourceType: 'purchase_return', sourceId: 'rec' })?.to).toBe('/purchasing/receipts/rec');
  });

  it('sends the selected payment date, observed balance and operation key for a partial settlement', () => {
    const fields = { accountId: 'bank', paymentDate: '2024-02-29', amount: '1.234,56', interest: '1,50', fine: '', discount: '' };
    expect(settlementBody(fields, '1500.00', 'op')).toEqual({
      id: 'op', accountId: 'bank', paymentDate: '2024-02-29', expectedRemaining: '1500.00',
      amount: '1234.56', interest: '1.50', fine: '0', discount: '0',
    });
    expect(settlementBody(fields, '1200.00', 'op')).toBeNull();
    expect(settlementBody({ ...fields, interest: '2,001' }, '1500.00', 'op')).toBeNull();
    expect(settlementBody({ ...fields, amount: '' }, '1500.00', 'op')).toBeNull();
  });

  it('a settlement pays amount + interest + fine − discount', () => {
    expect(settlementTotal({ amount: '600,00', interest: '6', fine: '1,50', discount: '0,30' })).toBe(60720);
    expect(settlementTotal({ amount: '', interest: '', fine: '', discount: '' })).toBe(0);
  });

  it('the installments typed must close the total', () => {
    expect(installmentsGap('1000', [{ amount: '600' }])).toBe(40000);
    expect(installmentsGap('1000', [{ amount: '600' }, { amount: '400,00' }])).toBe(0);
    expect(installmentsGap('0,3', [{ amount: '0,1' }, { amount: '0,2' }])).toBe(0);
    expect(installmentsGap('100', [{ amount: '120' }])).toBe(-2000);
  });

  it('the body of a title by mode', () => {
    const base = { ...emptyTitle('s1'), description: ' Aluguel ', categoryId: 'c1', total: '1.000,00', dueDate: '2026-12-10' };
    expect(titleBody('payable', base)).toMatchObject({ kind: 'payable', description: 'Aluguel', totalAmount: '1000.00', storeId: 's1', installments: [{ dueDate: '2026-12-10', amount: '1000.00' }] });
    expect(titleBody('payable', base)).not.toHaveProperty('repeat');
    expect(titleBody('payable', { ...base, repeat: 'monthly', repeatCount: '12' })).toMatchObject({ repeat: { frequency: 'monthly', count: 12 } });
    const term = titleBody('payable', { ...base, mode: 'term', paymentTermId: 't1', firstDueDate: '2026-11-05' });
    expect(term).toMatchObject({ installments: [], paymentTermId: 't1', firstDueDate: '2026-11-05' });
    const manual = titleBody('receivable', { ...base, mode: 'manual', rows: [{ key: 'a', id: 'i1', dueDate: '2026-11-10', amount: '600' }, { key: 'b', dueDate: '2026-12-10', amount: '400' }] });
    expect(manual.installments).toEqual([{ id: 'i1', dueDate: '2026-11-10', amount: '600' }, { dueDate: '2026-12-10', amount: '400' }]);
    expect(manual).not.toHaveProperty('paymentTermId');
  });

  it('what can be reversed, and where a title comes from', () => {
    expect(reversibleTransaction({ kind: 'settlement', reversedAt: null })).toBe(true);
    expect(reversibleTransaction({ kind: 'sale_return', reversedAt: null })).toBe(false);
    expect(reversibleTransaction({ kind: 'settlement', saleId: 'sale', reversedAt: null })).toBe(false);
    expect(reversibleTransaction({ kind: 'settlement', cashSessionId: 'cash', reversedAt: null })).toBe(false);
    expect(reversibleTransaction({ kind: 'settlement', reversedAt: '2026-11-02T00:00:00Z' })).toBe(false);
    expect(reversibleTransaction({ kind: 'cash_withdrawal', reversedAt: null })).toBe(false);
    expect(reversibleTransaction({ kind: 'reversal', reversedAt: null })).toBe(false);
    expect(titleSource({ sourceType: 'purchase_receipt', sourceId: 'r1' })).toEqual({ to: '/purchasing/receipts/r1', label: 'Recebimento de compra' });
    expect(titleSource({ sourceType: 'manual', sourceId: null })).toBeNull();
  });

  it('the difference of a closing and the money typed back', () => {
    expect(closingDifference('1.078,77', '1079.77')).toBe(-100);
    expect(closingDifference('1079,77', '1079.77')).toBe(0);
    expect(moneyInput('130.00')).toBe('130,00');
    expect(moneyInput('0.00')).toBe('');
  });
});
