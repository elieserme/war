import type { PendingLine } from '@/api/stock';

export type Operation = 'consume' | 'receive' | 'loss';

// The API accepts UUID v7 for offline-safe operation identifiers.
export function operationId() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  let time = Date.now();
  for (let i = 5; i >= 0; i--) {
    bytes[i] = time % 256;
    time = Math.floor(time / 256);
  }
  bytes[6] = (bytes[6] & 15) | 112;
  bytes[8] = (bytes[8] & 63) | 128;
  const hex = Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('');
  return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join('-');
}

function units(value: string) {
  if (!/^\d{1,14}([.,]\d{1,4})?$/.test(value.trim())) return null;
  const [whole, fraction = ''] = value.trim().split(/[.,]/);
  return BigInt(whole + fraction.padEnd(4, '0'));
}

function decimal(value: bigint) {
  const digits = value.toString().padStart(5, '0');
  return digits.slice(0, -4) + '.' + digits.slice(-4);
}

export function prepareLine(line: PendingLine, operation: Operation, text: string) {
  const quantity = units(text);
  const pending = units((operation === 'consume' ? line.remaining : line.inTransit) ?? '');
  if (!quantity || !pending || quantity > pending) return null;
  const lots = [];
  let left = quantity;
  for (const lot of line.pendingLots ?? []) {
    const available = units(lot.quantity);
    if (!available) return null;
    const take = available < left ? available : left;
    lots.push({ code: lot.code, quantity: decimal(take) });
    left -= take;
    if (!left) break;
  }
  if (lots.length && left) return null;
  return {
    lots, after: decimal(pending - quantity),
    item: {
      productId: line.productId, variantId: line.variantId, quantity: decimal(quantity),
      expectedPending: decimal(pending), ...(operation === 'loss' && lots.length ? { lots } : {}),
    },
  };
}
