import type { SalesOrder } from './sales';

export interface ReturnableLine {
  id: string;
  description: string;
  total: string;
  quantity: string;
  returnedQuantity: string;
  apportionedDiscount?: string;
  lots: unknown[];
}

export type SaleDetail = Omit<SalesOrder, 'items'> & {
  returnedAmount: string;
  items: (SalesOrder['items'][number] & ReturnableLine)[];
};

export interface ReturnRequest {
  id: string;
  reason: string;
  expectedReturnedAmount: string;
  expectedAmount: string;
  items: { saleItemId: string; quantity: string }[];
}

export interface ReturnReceipt {
  id: string;
  saleId: string;
  reason: string;
  amount: string;
  createdAt: string;
  cashSessionId: string;
  actorId: string;
  items: { saleItemId: string; quantity: number }[];
}

function scaled(value: string, places: number): bigint {
  const [whole, fraction = ''] = value.trim().replace(',', '.').split('.');
  if (!/^\d+([.,]\d+)?$/.test(value.trim()) || fraction.length > places)
    throw new Error(
      'Use quantidades positivas com até quatro casas decimais, sem separador de milhar.',
    );
  return BigInt(whole + fraction.padEnd(places, '0'));
}

function decimal(value: bigint, places: number) {
  const digits = value.toString().padStart(places + 1, '0');
  return digits.slice(0, -places) + '.' + digits.slice(-places);
}

export function remaining(line: ReturnableLine) {
  return decimal(
    scaled(line.quantity, 4) - scaled(line.returnedQuantity, 4),
    4,
  );
}

// Mirror SoldLine.Refunded: round cumulative cents, then subtract the previous rounded amount.
export function quoteReturn(
  lines: ReturnableLine[],
  quantities: Record<string, string>,
) {
  let cents = 0n;
  const items: ReturnRequest['items'] = [];
  for (const line of lines) {
    const raw = quantities[line.id]?.trim();
    if (!raw) continue;
    const quantity = scaled(raw, 4);
    if (quantity === 0n) continue;
    const before = scaled(line.returnedQuantity, 4);
    const sold = scaled(line.quantity, 4);
    if (before + quantity > sold)
      throw new Error(
        'A quantidade supera o saldo de ' + line.description + '.',
      );
    if (line.lots.length && quantity !== sold)
      throw new Error('Devolva a linha inteira dos itens com lote ou série.');
    const total =
      scaled(line.total, 2) - scaled(line.apportionedDiscount ?? '0', 2);
    const portion = (units: bigint) =>
      (total * units * 2n + sold) / (2n * sold);
    cents += portion(before + quantity) - portion(before);
    items.push({ saleItemId: line.id, quantity: decimal(quantity, 4) });
  }
  if (items.length > 500)
    throw new Error('Selecione no máximo 500 itens por devolução.');
  if (items.length && !cents)
    throw new Error('O total a devolver deve ser maior que zero.');
  return { items, expectedAmount: decimal(cents, 2) };
}
