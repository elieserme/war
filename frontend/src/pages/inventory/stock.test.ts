import { operationId, prepareLine } from './pending-stock';
import { describe, expect, it } from 'vitest';
import { addLine, itemsToLines, linesToReceiptItems, purchaseTotals } from '@/api/purchases';
import { purchaseBody, emptyPurchase } from '@/pages/purchasing/purchase-form-page';
import { adjustmentBody } from './adjustment-page';
import { belowMinimum } from './balances-page';
import { changedCounts } from './counts-page';
import { reversible, sourceLink } from './movements-page';

describe('purchases', () => {
  const cable = { id: 'p1', name: 'Cabo', costPrice: '12.5000', salePrice: '25.00' };

  it('adds a product at its cost, or one more of it', () => {
    const lines = addLine(addLine([], cable), cable);
    expect(lines).toHaveLength(1);
    expect(lines[0]).toMatchObject({ productId: 'p1', quantity: '2', unitCost: '12,5' });
  });

  it('totals like the API: round2(quantity × cost) − discount, plus freight and other costs', () => {
    const lines = [
      { ...addLine([], cable)[0], quantity: '3', unitCost: '0,3333', discount: '0,10' },
      { ...addLine([], { ...cable, id: 'p2' })[0], quantity: '10', unitCost: '12,50' },
    ];
    const totals = purchaseTotals(lines, '5', '1,5');
    expect(totals.lines).toEqual([90, 12500]);
    expect(totals.subtotal).toBe(12600);
    expect(totals.discount).toBe(10);
    expect(totals.total).toBe(12600 - 10 + 500 + 150);
  });

  it('a receipt line with a new sale price updates it; empty keeps it', () => {
    const lines = addLine(addLine([], cable), { ...cable, id: 'p2' });
    lines[0].newSalePrice = '29,90';
    expect(linesToReceiptItems(lines)).toEqual([
      { productId: 'p1', quantity: '1', unitCost: '12.5', discountAmount: '0', purchaseOrderItemId: null, updateSalePrice: true, newSalePrice: '29.90', lots: [] },
      { productId: 'p2', quantity: '1', unitCost: '12.5', discountAmount: '0', purchaseOrderItemId: null, updateSalePrice: false, newSalePrice: null, lots: [] },
    ]);
  });

  it('the items of a receipt of an order keep the item of the order', () => {
    const [line] = itemsToLines([{ id: 'r1', purchaseOrderItemId: 'o1', productId: 'p1', description: 'Cabo', quantity: '4.0000', unitCost: '12.5000', discountAmount: '0.00', apportionedCosts: '0.00', total: '50.00', updateSalePrice: false, newSalePrice: null, lots: [{ code: 'L1', quantity: '4.0000', expirationDate: '2027-01-31', manufacturingDate: null }] }]);
    expect(line).toMatchObject({ id: 'r1', purchaseOrderItemId: 'o1', quantity: '4', unitCost: '12,5', discount: '', newSalePrice: '' });
    expect(linesToReceiptItems([line])[0]).toMatchObject({ id: 'r1', purchaseOrderItemId: 'o1', lots: [{ code: 'L1', quantity: '4', expirationDate: '2027-01-31', manufacturingDate: null }] });
  });

  it('the body of an order and of a receipt', () => {
    const draft = { ...emptyPurchase('s1'), supplier: { id: 'f1', name: 'Fornecedor', document: null }, freight: '5', invoiceKey: '3526 1012 3456', lines: addLine([], cable) };
    expect(purchaseBody('order', draft)).toMatchObject({ supplierId: 'f1', storeId: 's1', warehouseId: null, freightAmount: '5', otherCosts: '0' });
    const receipt = purchaseBody('receipt', draft);
    expect(receipt).toMatchObject({ supplierId: 'f1', invoiceKey: '352610123456', generatePayable: true });
    expect(receipt).not.toHaveProperty('storeId');
  });
});

describe('stock', () => {
  it('an adjustment sends the counted balance; loss and the others the quantity', () => {
    const lines = [{ productId: 'p1', name: 'Cabo', value: '7,5' }];
    expect(adjustmentBody('w1', 'adjustment', lines, ' contagem ').items).toEqual([{ productId: 'p1', newQuantity: '7.5', notes: 'contagem' }]);
    expect(adjustmentBody('w1', 'loss', lines, '').items).toEqual([{ productId: 'p1', quantity: '7.5', notes: null }]);
  });

  it('below the minimum only with a minimum', () => {
    expect(belowMinimum({ available: '4.0000', minStock: '5.0000' })).toBe(true);
    expect(belowMinimum({ available: '5.0000', minStock: '5.0000' })).toBe(false);
    expect(belowMinimum({ available: '0.0000', minStock: '0.0000' })).toBe(false);
  });

  it('only the counts typed that changed are saved', () => {
    const items = [
      { productId: 'a', countedQuantity: '3.0000' },
      { productId: 'b', countedQuantity: null },
    ];
    expect(changedCounts(items, { a: '3', b: '0', c: '2,5', d: '' })).toEqual([
      { productId: 'b', countedQuantity: '0' },
      { productId: 'c', countedQuantity: '2.5' },
    ]);
  });

  it('a movement links to its document; only manual ones are reversed', () => {
    expect(sourceLink({ sourceType: 'purchase_receipt', sourceId: 'r1' })).toEqual({ to: '/purchasing/receipts/r1', label: 'Recebimento' });
    expect(sourceLink({ sourceType: 'manual', sourceId: 'm1' })).toBeNull();
    expect(reversible({ sourceType: 'manual', reason: 'loss' })).toBe(true);
    expect(reversible({ sourceType: 'manual', reason: 'reversal' })).toBe(false);
    expect(reversible({ sourceType: 'sales_order', reason: 'sale' })).toBe(false);
  });
});

it('keeps inventory counts separate for variants of the same product', () => {
  const rows = [
    { productId: 'a', variantId: 'v1', countedQuantity: '2.0000' },
    { productId: 'a', variantId: 'v2', countedQuantity: null },
  ];
  expect(changedCounts(rows, { v1: '2', v2: '0' })).toEqual([
    { productId: 'a', variantId: 'v2', countedQuantity: '0' },
  ]);
});

it('reviews only the remaining batches with exact four-place quantities', () => {
  const line = { productId: 'p', variantId: 'v', quantity: '9', inTransit: '1.2000', remaining: '0.1000',
    pendingLots: [{ code: 'A', quantity: '0.1000' }, { code: 'B', quantity: '1.1000' }] };
  const result = prepareLine(line, 'loss', '0,3001');
  expect(result?.item.lots).toEqual([{ code: 'A', quantity: '0.1000' }, { code: 'B', quantity: '0.2001' }]);
  expect(result?.after).toBe('0.8999');
  expect(result?.item.expectedPending).toBe('1.2000');
  expect(prepareLine(line, 'consume', '0.1')?.item.lots).toBeUndefined();
  expect(prepareLine(line, 'consume', '0.2')).toBeNull();
  for (const bad of ['0', '-1', '1.2001', '1e0', '0.00001']) expect(prepareLine(line, 'receive', bad)).toBeNull();
  expect(operationId()).toMatch(/^[a-f0-9]{8}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/);
});
