import { describe, expect, it } from 'vitest';
import { cents, computeTotals, discountPercentOf, fromCents, paymentBalance, type PaymentMethod, type SalesOrder, type SalesPrint } from '@/api/sales';
import { rowsToPayments } from './payment-dialog';
import { whatsappText, whatsappUrl } from './sale-done';
import { addProduct, draftToBody, emptyDraft, orderToDraft } from './sale-draft';

const product = (id: string, salePrice: string, extra: Record<string, unknown> = {}) => ({
  id,
  name: `Produto ${id}`,
  sku: id.toUpperCase(),
  imageThumbUrl: null,
  allowFraction: false,
  salePrice,
  promoPrice: null,
  promoStartsAt: null,
  promoEndsAt: null,
  ...extra,
});

describe('totals', () => {
  it('match POST /sales-orders/calculate', () => {
    // The answer of the API for 2 x 33,80 + 2 x 37,93 with R$ 5,00 off: 143,46 − 5,00 = 138,46
    const totals = computeTotals({
      items: [
        { quantity: '2', unitPrice: '33.80' },
        { quantity: '2', unitPrice: '37.93' },
      ],
      generalDiscountAmount: '5',
    });
    expect(fromCents(totals.subtotal)).toBe('143.46');
    expect(fromCents(totals.discount)).toBe('5.00');
    expect(fromCents(totals.total)).toBe('138.46');
  });

  it('item and general discounts in percent, freight and other amounts', () => {
    const totals = computeTotals({
      items: [{ quantity: '3', unitPrice: '10.00', discountPercent: '10' }],
      discountPercent: '50',
      freightAmount: '12.50',
      otherAmount: '1',
    });
    // 30,00 − 3,00 = 27,00; 50% of the items = 13,50; + 13,50 of freight and other
    expect(totals.items[0]).toEqual({ gross: 3000, discount: 300, total: 2700 });
    expect(totals.general).toBe(1350);
    expect(fromCents(totals.total)).toBe('27.00');
    expect(discountPercentOf(totals)).toBe(55);
  });

  it('fractions and the cents of floats', () => {
    expect(computeTotals({ items: [{ quantity: '0,5', unitPrice: '0.10' }] }).total).toBe(5);
    expect(computeTotals({ items: [{ quantity: '3', unitPrice: '0.10' }] }).total).toBe(30);
    expect(cents('1.005')).toBe(101);
    expect(cents('')).toBe(0);
  });
});

describe('payments', () => {
  const cash = { id: 'cash', name: 'Dinheiro', kind: 'cash', maxInstallments: 1, generatesReceivable: false, allowsChange: true, availableInPos: true, sortOrder: 1, active: true, daysToSettle: 0, feePercent: '0', financialAccountId: null } satisfies PaymentMethod;
  const card = { ...cash, id: 'card', name: 'Crédito', kind: 'credit_card', maxInstallments: 6, allowsChange: false } satisfies PaymentMethod;

  it('what is left and the change', () => {
    const payments = rowsToPayments([
      { method: card, amount: '50,00', received: '', installments: 3 },
      { method: cash, amount: '55,53', received: '100', installments: 1 },
    ]);
    expect(payments).toEqual([
      { paymentMethodId: 'card', amount: '50.00', installments: 3, receivedAmount: null },
      { paymentMethodId: 'cash', amount: '55.53', installments: 1, receivedAmount: '100.00' },
    ]);
    expect(paymentBalance(10553, payments)).toEqual({ paid: 10553, remaining: 0, change: 4447 });
    expect(paymentBalance(20000, payments).remaining).toBe(9447);
  });

  it('received only on the methods that give change, and only above the amount', () => {
    expect(rowsToPayments([{ method: card, amount: '10', received: '50', installments: 1 }])[0].receivedAmount).toBeNull();
    expect(rowsToPayments([{ method: cash, amount: '10', received: '10', installments: 1 }])[0].receivedAmount).toBeNull();
  });
});

describe('the draft of a sale', () => {
  it('adds a product, one more of the same line', () => {
    let items = addProduct([], product('a', '10.00'));
    items = addProduct(items, product('b', '5.00', { promoPrice: '4.00', promoStartsAt: '2020-01-01T00:00:00Z', promoEndsAt: '2099-01-01T00:00:00Z' }));
    items = addProduct(items, product('a', '10.00'));
    expect(items.map((item) => [item.productId, item.quantity, item.unitPrice])).toEqual([
      ['a', '2', '10,00'],
      ['b', '1', '4,00'],
    ]);
  });

  it('is the body of the API', () => {
    const draft = {
      ...emptyDraft(),
      customer: { id: 'c1', name: 'Ana', document: null },
      items: addProduct([], product('a', '10.00')),
      discountMode: 'percent' as const,
      discount: '5,5',
      freight: '12,50',
      notes: '  entregar à tarde ',
    };
    expect(draftToBody(draft, { storeId: 's1', channel: 'counter' })).toEqual({
      channel: 'counter',
      storeId: 's1',
      customerId: 'c1',
      items: [{ productId: 'a', quantity: '1', unitPrice: '10.00', discountPercent: '0', notes: null, lots: [] }],
      discountPercent: '5.5',
      generalDiscountAmount: '0',
      freightAmount: '12.50',
      otherAmount: '0',
      sellerId: null,
      validUntil: null,
      notes: 'entregar à tarde',
      internalNotes: null,
    });
  });

  it('comes back from an order', () => {
    const order = {
      customerId: 'c1',
      customerName: 'Ana',
      customerDocument: '52998224725',
      items: [{ id: 'i1', productId: 'a', description: 'Cabo', quantity: '2.0000', unitPrice: '25.52', discountPercent: '0.0000', notes: null }],
      discountPercent: '0.0000',
      generalDiscountAmount: '5.00',
      freightAmount: '0.00',
      otherAmount: '0.00',
      sellerId: 'u1',
      validUntil: '2026-11-17',
      notes: null,
      internalNotes: null,
    } as unknown as SalesOrder;
    const draft = orderToDraft(order);
    expect(draft.items[0]).toMatchObject({ id: 'i1', name: 'Cabo', quantity: '2', unitPrice: '25,52', discountPercent: '' });
    expect(draft).toMatchObject({ discountMode: 'amount', discount: '5,00', freight: '', sellerId: 'u1', validUntil: '2026-11-17' });
    expect(draftToBody(draft, { storeId: 's', channel: 'counter' }).items[0]).toMatchObject({ id: 'i1', quantity: '2', unitPrice: '25.52' });
  });
});

it('preserves selected packs, fixed discounts, commission and lot identity on edit', () => {
  const line = {
    id: 'line', productId: 'p', variantId: 'v', packageId: 'pack', sku: 'P-2', quantity: '2.0000', unitPrice: '20.00',
    discountPercent: '0.0000', discountAmount: '3.00', commissionPercent: '2.5000',
    lots: [{ lotId: 'lot', code: 'L1', batchCode: 'B1', quantity: '2.0000', expirationDate: '2030-01-01' }],
  };
  const draft = orderToDraft({
    warehouseId: 'site', issueDate: '2026-01-10', items: [line, { ...line, id: 'second', discountPercent: '5.0000', discountAmount: '2.00' }],
  } as unknown as SalesOrder);
  expect(addProduct(draft.items, product('p', '20.00'))).toHaveLength(3);
  const body = draftToBody(draft, { storeId: 'store', channel: 'counter' });
  expect(body).toMatchObject({ warehouseId: 'site', issueDate: '2026-01-10' });
  expect(body.items[0]).toMatchObject({
    variantId: 'v', packageId: 'pack', discountAmount: '3.00', commissionPercent: '2.5000',
    lots: [{ lotId: 'lot', code: 'L1', batchCode: 'B1', quantity: '2', expirationDate: '2030-01-01' }],
  });
  expect(body.items[1]).not.toHaveProperty('discountAmount');
});

it('keeps saved sale conditions and allows clearing both explicitly', () => {
  const conditions = { paymentTermId: 'term', deliveryDate: '2027-01-01' };
  const draft = orderToDraft({ items: [], conditions } as unknown as SalesOrder);
  const options = { storeId: 's', channel: 'counter' as const };
  expect(draftToBody(draft, options).conditions).toEqual(conditions);
  expect(draftToBody({ ...draft, paymentTermId: '', deliveryDate: '' }, options).conditions)
    .toEqual({ paymentTermId: null, deliveryDate: null });
  expect(draftToBody(emptyDraft(), options)).not.toHaveProperty('conditions');
});

describe('WhatsApp', () => {
  const data = {
    company: { name: 'Loja X Ltda' },
    store: { name: 'MATRIZ' },
    customer: { name: 'Ana', phone: '11987654321' },
    order: { code: 'PV-000201', items: [{ quantity: '2.0000', description: 'Cabo', total: '51.04' }], discountAmount: '0.00', total: '51.04' },
    payments: [{ method: 'Cartão de crédito', amount: '51.04', installments: 3, receivedAmount: null }],
    totalInWords: '',
  } as unknown as SalesPrint;

  it('sums up the sale and goes to the phone of the customer', () => {
    const text = whatsappText(data);
    expect(text).toContain('*MATRIZ*');
    expect(text).toContain('2 x Cabo — R$ 51,04');
    expect(text).toContain('*Total: R$ 51,04*');
    expect(text).toContain('Pagamento: Cartão de crédito 3x');
    expect(whatsappUrl(data)).toMatch(/^https:\/\/wa\.me\/5511987654321\?text=/);
    expect(whatsappUrl({ ...data, customer: null })).toMatch(/^https:\/\/wa\.me\/\?text=/);
  });
});
