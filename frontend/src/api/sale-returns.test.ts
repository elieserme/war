import { expect, it } from 'vitest';
import { quoteReturn, remaining } from './sale-returns';

const line = {
  id: 'a',
  description: 'Produto',
  total: '10.00',
  quantity: '3.0000',
  returnedQuantity: '0.0000',
  lots: [],
};

it('conserves cents across three partial refunds', () => {
  const parts = ['0.0000', '1.0000', '2.0000'].map(
    (returnedQuantity) =>
      quoteReturn([{ ...line, returnedQuantity }], { a: '1' }).expectedAmount,
  );
  expect(parts).toEqual(['3.33', '3.34', '3.33']);
  expect(
    quoteReturn([{ ...line, total: '0.01', quantity: '2.0000' }], { a: '1' })
      .expectedAmount,
  ).toBe('0.01');
});

it('uses the sold quantity and line net, including discounts', () => {
  expect(quoteReturn([{ ...line, total: '57.00' }], { a: '1,125' })).toEqual({
    items: [{ saleItemId: 'a', quantity: '1.1250' }],
    expectedAmount: '21.38',
  });
  expect(remaining({ ...line, returnedQuantity: '2.9999' })).toBe('0.0001');
});

it('rejects overages, excess precision, partial lots, negative quantities and zero refunds', () => {
  for (const a of ['3.0001', '1,12345', '-1', '1e2', '0.0001'])
    expect(() => quoteReturn([line], { a })).toThrow();
  expect(() => quoteReturn([{ ...line, lots: [{}] }], { a: '1' })).toThrow(
    /inteira/,
  );
  expect(
    quoteReturn([{ ...line, lots: [{}] }], { a: '3' }).expectedAmount,
  ).toBe('10.00');
});

it('deducts the allocated order discount exactly once over partial returns', () => {
  const parts = ['0.0000', '1.0000', '2.0000'].map(
    (returnedQuantity) =>
      quoteReturn(
        [
          {
            ...line,
            total: '30.00',
            apportionedDiscount: '0.01',
            returnedQuantity,
          },
        ],
        { a: '1' },
      ).expectedAmount,
  );
  expect(parts).toEqual(['10.00', '9.99', '10.00']);
});
