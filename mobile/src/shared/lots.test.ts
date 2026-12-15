import {addLot, expirationState, isTracked, lotLines, lotQuantityIn, lotsBody, lotsProblem, lotsSummary, lotsTotal, placesOf, trackingOf} from './lots';
import {addProduct, addProductLot, itemsBody, linesWithoutLots} from './sale';
import {addItem, itemLines, itemsBody as orderItemsBody} from './serviceOrder';

const place = (warehouseId: string, storeId: string, quantity: string, code = warehouseId.toUpperCase()) => ({
  warehouseId,
  warehouseCode: code,
  warehouseName: code,
  storeId,
  storeName: storeId,
  quantity,
});

describe('lots of a line', () => {
  it('knows the tracking of a product (none on one mirrored before it existed)', () => {
    expect(trackingOf({tracking: 'serial'})).toBe('serial');
    expect(trackingOf({})).toBe('none');
    expect(trackingOf(null)).toBe('none');
    expect(isTracked('lot')).toBe(true);
    expect(isTracked('none')).toBe(false);
  });

  it('sends the lots typed: blank codes out, a serial number is 1', () => {
    const lines = [
      {code: ' L1 ', quantity: '2,5'},
      {code: '', quantity: '3'},
      {code: 'L2', quantity: ''},
    ];
    expect(lotsBody(lines, 'lot')).toEqual([
      {code: 'L1', quantity: '2.5'},
      {code: 'L2', quantity: '1'},
    ]);
    expect(lotsBody(lines, 'serial')).toEqual([
      {code: 'L1', quantity: '1'},
      {code: 'L2', quantity: '1'},
    ]);
    expect(lotsTotal(lines, 'lot')).toBe(3.5);
  });

  it('checks that the lots add up to the quantity, without repeats', () => {
    expect(lotsProblem('none', '3', [])).toBeNull();
    expect(lotsProblem('lot', '3', [])).toBe('missing');
    expect(lotsProblem('lot', '3', [{code: 'L1', quantity: '2'}])).toBe('sum');
    expect(lotsProblem('lot', '3,5', [{code: 'L1', quantity: '2'}, {code: 'L2', quantity: '1,5'}])).toBeNull();
    expect(lotsProblem('serial', '2', [{code: 'S1', quantity: '1'}, {code: 's1', quantity: '1'}])).toBe('repeated');
    expect(lotsProblem('serial', '2', [{code: 'S1', quantity: '1'}, {code: 'S2', quantity: '1'}])).toBeNull();
  });

  it('adds a code: a lot takes one more, a serial number goes in once', () => {
    let lots = addLot([], 'L1', 'lot');
    lots = addLot(lots, 'l1', 'lot', 2);
    lots = addLot(lots, 'L2', 'lot');
    expect(lots).toEqual([
      {code: 'L1', quantity: '3'},
      {code: 'L2', quantity: '1'},
    ]);
    expect(addLot([{code: 'S1', quantity: '1'}], 's1', 'serial')).toHaveLength(1);
    expect(addLot([], '  ', 'serial')).toEqual([]);
    expect(lotsSummary(lots, 'lot')).toBe('L1 (3), L2 (1)');
    expect(lotsSummary([{code: 'S1', quantity: '1'}, {code: 'S2', quantity: '1'}], 'serial')).toBe('S1, S2');
    expect(lotLines([{code: 'L9', quantity: '2.5000'}])).toEqual([{code: 'L9', quantity: '2,5'}]);
  });

  it('knows the expiration and where the lot is (the store of now first)', () => {
    const now = new Date(2026, 11, 15, 10);
    expect(expirationState(null, now)).toBeNull();
    expect(expirationState('2026-12-14', now)).toBe('expired');
    expect(expirationState('2026-12-15', now)).toBe('soon');
    expect(expirationState('2027-01-14', now)).toBe('soon');
    expect(expirationState('2027-02-01', now)).toBe('ok');
    const lot = {quantity: '7', balances: [place('w2', 's2', '4', 'B'), place('w1', 's1', '3', 'A'), place('w3', 's1', '0', 'C')]};
    expect(lotQuantityIn(lot, 's1')).toBe(3);
    expect(lotQuantityIn(lot, null)).toBe(7);
    expect(placesOf(lot, 's2').map((p) => p.warehouseId)).toEqual(['w2', 'w1']);
  });
});

const serialPhone = {id: 'p1', name: 'Celular', sku: 'CEL', imageThumbUrl: null, allowFraction: false, salePrice: '1000.00', promoPrice: null, promoStartsAt: null, promoEndsAt: null, tracking: 'serial' as const};
const milk = {...serialPhone, id: 'p2', name: 'Leite', sku: 'LEI', salePrice: '5.00', tracking: 'lot' as const};

describe('the lots of the sale', () => {
  it('a tracked product opens its line with lots; they go in the body when given', () => {
    const lines = addProduct(addProduct([], milk), {...milk, id: 'p3', tracking: 'none'});
    expect(lines[0]).toMatchObject({tracking: 'lot', lots: []});
    expect(lines[1].tracking).toBeUndefined();
    expect(linesWithoutLots(lines).map((l) => l.productId)).toEqual(['p2']);
    const given = lines.map((l, i) => (i === 0 ? {...l, lots: [{code: 'L1', quantity: '1'}]} : l));
    expect(linesWithoutLots(given)).toEqual([]);
    expect(itemsBody(given)).toEqual([
      {productId: 'p2', quantity: '1', unitPrice: '5.00', discountPercent: '0', lots: [{code: 'L1', quantity: '1'}]},
      {productId: 'p3', quantity: '1', unitPrice: '5.00', discountPercent: '0'},
    ]);
  });

  it('a serial number read adds its product with it, once', () => {
    let lines = addProductLot([], serialPhone, 'SN1');
    lines = addProductLot(lines, serialPhone, 'SN2');
    lines = addProductLot(lines, serialPhone, 'sn1');
    expect(lines).toHaveLength(1);
    expect(lines[0]).toMatchObject({quantity: '2', tracking: 'serial', lots: [{code: 'SN1', quantity: '1'}, {code: 'SN2', quantity: '1'}]});
    expect(linesWithoutLots(lines)).toEqual([]);
  });
});

describe('the lots of the parts of a service order', () => {
  it('keeps the lots of the items read and sends them', () => {
    const lines = itemLines([
      {
        id: 'i1',
        productId: 'p2',
        kind: 'product',
        description: 'Leite',
        quantity: '2.0000',
        unitPrice: '5.00',
        discountAmount: '0.00',
        lots: [{code: 'L1', quantity: '2.0000'}],
        stockApplied: false,
      } as never,
    ]);
    expect(lines[0]).toMatchObject({lots: [{code: 'L1', quantity: '2'}], stockApplied: false});
    const more = addItem(lines, {...serialPhone, kind: 'product'});
    expect(more[1]).toMatchObject({tracking: 'serial', lots: []});
    expect(orderItemsBody(more)).toEqual([
      {id: 'i1', productId: 'p2', quantity: '2', unitPrice: '5.00', discountAmount: '0', lots: [{code: 'L1', quantity: '2'}]},
      {productId: 'p1', quantity: '1', unitPrice: '1000.00', discountAmount: '0'},
    ]);
  });
});
