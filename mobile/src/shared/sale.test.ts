import type {SalesPrint} from '../api/types';
import {cents, fromCents, parseDateText, parseDecimal} from './format';
import {receiptHtml} from './receipt';
import {
  addProduct,
  cartToBody,
  cartTotals,
  discountPercentOf,
  emptyCart,
  paymentBalance,
  personTypeOf,
  rowsToPayments,
  shortLines,
  stepQuantity,
  validQuantity,
  type PaymentRow,
} from './sale';

const coffee = {id: 'p1', name: 'Café', sku: 'CAF', imageThumbUrl: null, allowFraction: false, salePrice: '10.00', promoPrice: null, promoStartsAt: null, promoEndsAt: null};
const rice = {...coffee, id: 'p2', name: 'Arroz a granel', sku: 'ARR', allowFraction: true, salePrice: '3.33'};

test('the same product adds to its line; another one opens a line', () => {
  let lines = addProduct([], coffee);
  lines = addProduct(lines, coffee);
  lines = addProduct(lines, rice, 1.5);
  expect(lines.map((l) => [l.productId, l.quantity, l.unitPrice])).toEqual([
    ['p1', '2', '10,00'],
    ['p2', '1,5', '3,33'],
  ]);
  expect(stepQuantity(lines, lines[0].key, -2).map((l) => l.productId)).toEqual(['p2']);
});

test('a product without fractions takes whole quantities only', () => {
  expect(validQuantity({quantity: '2', allowFraction: false})).toBe(true);
  expect(validQuantity({quantity: '1,5', allowFraction: false})).toBe(false);
  expect(validQuantity({quantity: '1,5', allowFraction: true})).toBe(true);
  expect(validQuantity({quantity: '0', allowFraction: true})).toBe(false);
  expect(validQuantity({quantity: 'x', allowFraction: true})).toBe(false);
});

test('the totals follow the rules of the API: discount of each line, then the general one', () => {
  const lines = addProduct(addProduct([], coffee, 3), rice, 1.5);
  lines[0].discountPercent = '10';
  const cart = {...emptyCart(), lines, discountPercent: '5'};
  // 30.00 − 3.00 = 27.00; 1.5 × 3.33 = 5.00 (4.995 rounds); items 32.00; general 5% = 1.60
  expect(cartTotals(cart)).toEqual({subtotal: 3500, discount: 460, total: 3040});
  expect(discountPercentOf(cartTotals(cart))).toBeCloseTo(13.14, 2);
  expect(cartToBody(cart, 's1')).toEqual({
    channel: 'mobile',
    storeId: 's1',
    customerId: null,
    discountPercent: '5',
    items: [
      {productId: 'p1', quantity: '3', unitPrice: '10.00', discountPercent: '10'},
      {productId: 'p2', quantity: '1.5', unitPrice: '3.33', discountPercent: '0'},
    ],
  });
});

const row = (patch: Partial<PaymentRow>): PaymentRow => ({
  key: 'k',
  method: {id: 'm', name: 'Dinheiro', kind: 'cash', allowsChange: true, generatesReceivable: false, maxInstallments: 1},
  amount: '',
  received: '',
  installments: 1,
  authorizationCode: '',
  firstDueDate: '',
  ...patch,
});

test('payments: what is left and the change of the cash', () => {
  const payments = rowsToPayments([
    row({amount: '20,00', received: '50'}),
    row({method: {id: 'c', name: 'Crédito', kind: 'credit_card', allowsChange: false, generatesReceivable: false, maxInstallments: 6}, amount: '10,40', received: '99', installments: 3, authorizationCode: ' A1 '}),
  ]);
  expect(payments).toEqual([
    {paymentMethodId: 'm', amount: '20.00', installments: 1, receivedAmount: '50.00', authorizationCode: null, firstDueDate: null},
    {paymentMethodId: 'c', amount: '10.40', installments: 3, receivedAmount: null, authorizationCode: 'A1', firstDueDate: null},
  ]);
  expect(paymentBalance(3040, payments)).toEqual({paid: 3040, remaining: 0, change: 3000});
});

test('a 409 insufficient_stock points to the lines of the cart', () => {
  const lines = addProduct(addProduct([], coffee), rice);
  expect(shortLines({'items[1]': ['ARR: disponível 0, necessário 1.']}, lines)).toEqual({[lines[1].key]: 'ARR: disponível 0, necessário 1.'});
});

test('typed values in pt-BR', () => {
  expect(parseDecimal('1.234,56')).toBe('1234.56');
  expect(parseDecimal('R$ 10')).toBe('10');
  expect(parseDecimal('abc')).toBeNull();
  expect(cents('10,005')).toBe(1001);
  expect(fromCents(1234)).toBe('12.34');
  expect(parseDateText('20/12/2026')).toBe('2026-12-20');
  expect(parseDateText('31/02/2026')).toBeNull();
  expect(personTypeOf('11.222.333/0001-81')).toBe('company');
  expect(personTypeOf('')).toBe('individual');
});

test('the receipt escapes what it prints and says it is not fiscal', () => {
  const data = {
    company: {name: 'Loja <A&B>', document: '11222333000181', email: null, phone: null, address: null},
    store: {name: 'Centro', openingHours: 'Seg a sáb, 8h às 18h'},
    customer: null,
    payments: [{method: 'Dinheiro', amount: '50.00', installments: 1, receivedAmount: '60.00'}],
    totalInWords: 'cinquenta reais',
    order: {
      status: 'completed',
      code: 'V-1',
      completedAt: '2026-11-20T15:00:00Z',
      issueDate: '2026-11-20',
      subtotal: '50.00',
      discountAmount: '0.00',
      freightAmount: '0.00',
      otherAmount: '0.00',
      total: '50.00',
      changeAmount: '10.00',
      items: [{line: 1, description: 'Café', quantity: '5.0000', unitCode: 'UN', unitPrice: '10.00', discountAmount: '0.00', total: '50.00'}],
    },
  } as unknown as SalesPrint;
  const html = receiptHtml(data);
  expect(html).toContain('Loja &lt;A&amp;B&gt;');
  expect(html).toContain('COMPROVANTE DE VENDA V-1');
  expect(html).toContain('Não é documento fiscal');
  expect(html).toContain('CNPJ 11.222.333/0001-81');
  expect(html).toContain('Troco');
  data.order.schedule = [{paymentTermId: 'term', name: '<Prazo>', amount: '29.90', dueDate: '2027-01-15'}];
  expect(receiptHtml(data)).not.toContain('Parcelamento confirmado');
  data.order.scheduleApplied = true;
  expect(receiptHtml(data)).toContain('&lt;Prazo&gt;');
  expect(receiptHtml(data)).toContain('15/01/2027');
  expect(receiptHtml(data)).toContain('29,90');
  expect(html).toContain('Horário: Seg a sáb, 8h às 18h');
});
