import { describe, expect, test, vi } from 'vitest';
import { api } from './client';
import { createNfeImport } from './nfe-import';
import { positiveMeasure, linesToReceiptItems, itemsToLines, type PurchaseReceiptItem, initialChoices, nfeImportBody, nfeUnitCost, type NfePreview, unresolved } from './purchases';

const item = (number: number, extra: Partial<NfePreview['items'][number]> = {}): NfePreview['items'][number] => ({
  number,
  code: `C${number}`,
  barcode: null,
  description: `Item ${number}`,
  ncm: null,
  cest: null,
  cfop: '5102',
  unit: 'CX',
  unitId: null,
  quantity: '2.0000',
  unitCost: '15.0000',
  discountAmount: '0.00',
  total: '30.00',
  product: null,
  match: null,
  ...extra,
});

const preview = {
  xml: '<nfeProc/>',
  items: [
    item(1, { product: { id: 'p1', name: 'Refrigerante', sku: 'REFRI', barcode: '7894900011517', salePrice: '5.00', unit: 'UN' }, match: 'barcode' }),
    item(2),
    item(3, { unitId: 'u-cx' }),
  ],
} as NfePreview;

describe('the import of the NF-e', () => {
  test('replays the same receipt operation after losing the response and starts fresh for another review', async () => {
    const body = nfeImportBody(preview, initialChoices(preview, 'u'), {
      supplierId: null, warehouseId: 'w', paymentTermId: '', generatePayable: true,
    });
    const receipt = { id: 'saved', code: 'REC-000001', status: 'draft' };
    const send = vi.spyOn(api, 'post').mockRejectedValueOnce(new TypeError('offline')).mockResolvedValue(receipt);
    try {
      const submit = createNfeImport();
      await expect(submit(body)).rejects.toThrow('offline');
      await expect(submit(body)).resolves.toEqual(receipt);
      const first = send.mock.calls[0];
      expect(first).toEqual(['/purchase-receipts/import-nfe', { ...body, id: expect.stringMatching(/^[a-f0-9]{8}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/) }]);
      expect(send.mock.calls[1]).toEqual(first);
      await createNfeImport()(body);
      expect(send.mock.calls[2][1]).not.toEqual(first[1]);
    } finally {
      send.mockRestore();
    }
  });
  test('the items found keep their product; the others wait for a choice', () => {
    const choices = initialChoices(preview, 'u-un');
    expect(choices.map(unresolved)).toEqual([false, true, true]);
    expect(choices[0].product?.id).toBe('p1');
    expect(choices[1]).toMatchObject({ mode: 'link', sku: 'C2', name: 'Item 2', unitId: 'u-un', quantity: '2' });
    expect(choices[2].unitId).toBe('u-cx');
  });

  test('the body links, creates and converts the quantity', () => {
    const choices = initialChoices(preview, 'u-un');
    choices[0].newSalePrice = '5,50';
    choices[1] = { ...choices[1], product: { id: 'p2', name: 'Outro', sku: 'X' } };
    choices[2] = { ...choices[2], mode: 'create', sku: ' ', name: 'Copo 200ml', salePrice: '0,50', quantity: '100' };
    const body = nfeImportBody(preview, choices, { supplierId: null, warehouseId: 'w1', paymentTermId: '', generatePayable: true });
    expect(body).toMatchObject({ xml: '<nfeProc/>', warehouseId: 'w1', paymentTermId: null, generatePayable: true });
    expect(body.items).toEqual([
      { number: 1, productId: 'p1', newProduct: null, quantity: null, newSalePrice: '5.50' },
      { number: 2, productId: 'p2', newProduct: null, quantity: null, newSalePrice: null },
      { number: 3, productId: null, newProduct: { sku: null, name: 'Copo 200ml', unitId: 'u-cx', salePrice: '0.50' }, quantity: '100', newSalePrice: null },
    ]);
  });

  test('the unit cost is the value of the item by the quantity in stock', () => {
    expect(nfeUnitCost(item(1), '2')).toBe(15);
    expect(nfeUnitCost(item(1), '100')).toBe(0.3);
    expect(nfeUnitCost(item(1), '0')).toBeNull();
    expect(nfeUnitCost(item(1), '')).toBeNull();
  });
});

test('receipt measures round-trip without changing the default payload', () => {
  const lines = itemsToLines([{ productId: 'p', quantity: '2', unitCost: '10', weightKg: '1.2500' } as PurchaseReceiptItem]);
  expect(lines[0].measure).toBe('1,25');
  expect(linesToReceiptItems(lines)[0]).not.toHaveProperty('weightKg');
  expect(linesToReceiptItems(lines, 'weightKg')[0]).toHaveProperty('weightKg', '1.25');
  expect(linesToReceiptItems(lines, 'volumeLiters')[0]).toHaveProperty('volumeLiters', '1.25');
  for (const value of ['', '0', '-1', '1,12345', '1.000,5', '100000000']) expect(positiveMeasure(value)).toBeNull();
});
