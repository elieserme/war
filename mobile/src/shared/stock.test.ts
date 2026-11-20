import {availableByProduct, lookupProduct} from '../api/stock';
import {resetSessionForTests, saveSession} from '../auth/session';
import type {AuthResponse, StockBalance} from '../api/types';
import {currentPrice, formatMoney, formatQuantity, MOVEMENT_REASON} from './format';
import {shareText, sortBalances} from './product';

jest.mock('expo-secure-store', () => ({
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const fetchMock = jest.fn();
globalThis.fetch = fetchMock as unknown as typeof fetch;

const product = {name: 'Café Torrado', sku: 'CAF-1', salePrice: '25.00', promoPrice: '19.90', promoStartsAt: '2026-11-01T00:00:00Z', promoEndsAt: '2026-11-30T23:59:59Z'};

test('the promotional price counts only inside its period', () => {
  expect(currentPrice(product, new Date('2026-11-20T12:00:00Z'))).toEqual({price: '19.90', promo: true});
  expect(currentPrice(product, new Date('2026-12-01T12:00:00Z'))).toEqual({price: '25.00', promo: false});
  expect(currentPrice({...product, promoPrice: null}, new Date('2026-11-20T12:00:00Z')).promo).toBe(false);
});

test('money and quantities in pt-BR', () => {
  expect(formatMoney('1234.5').replace(/\s/g, ' ')).toBe('R$ 1.234,50');
  expect(formatQuantity('2.5000')).toBe('2,5');
  expect(formatMoney(null)).toBe('—');
  expect(MOVEMENT_REASON.sale).toBe('Venda');
});

test('the available quantity of a card sums the warehouses of the store', () => {
  expect(availableByProduct([
    {productId: 'a', available: '2.0000'},
    {productId: 'a', available: '1.5000'},
    {productId: 'b', available: '0.0000'},
  ])).toEqual({a: 3.5, b: 0});
});

test('the balances of the store of now come first', () => {
  const row = (storeId: string, warehouseCode: string) => ({storeId, warehouseCode}) as StockBalance;
  expect(sortBalances([row('s2', 'A'), row('s1', 'B'), row('s1', 'A')], 's1').map((r) => r.storeId + r.warehouseCode)).toEqual(['s1A', 's1B', 's2A']);
});

test('sharing sends the name, the SKU and the price of now', () => {
  expect(shareText(product, new Date('2026-12-01T12:00:00Z')).replace(/\s/g, ' ')).toBe('Café Torrado SKU CAF-1 R$ 25,00');
});

test('a code the API does not know is null; other errors go up', async () => {
  resetSessionForTests();
  await saveSession({accessToken: 'a', refreshToken: 'r'} as AuthResponse, false);
  const answer = (status: number, body: unknown) =>
    ({ok: status < 300, status, headers: {get: () => null}, text: async () => JSON.stringify(body), json: async () => body}) as unknown as Response;
  fetchMock.mockResolvedValueOnce(answer(404, {status: 404, code: 'not_found'}));
  await expect(lookupProduct(' 789 ')).resolves.toBeNull();
  expect(fetchMock.mock.calls[0][0]).toMatch(/\/products\/lookup\?code=789$/);
  fetchMock.mockResolvedValueOnce(answer(403, {status: 403, code: 'forbidden'}));
  await expect(lookupProduct('789')).rejects.toMatchObject({status: 403});
});
