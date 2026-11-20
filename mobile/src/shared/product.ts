/** What the product detail shows (07 §8.3), apart from the screen. */
import type {Product, StockBalance} from '../api/types';
import {currentPrice, formatMoney} from './format';

/** The text of "Compartilhar": the name, the SKU and the price of now. */
export function shareText(product: Pick<Product, 'name' | 'sku' | 'salePrice' | 'promoPrice' | 'promoStartsAt' | 'promoEndsAt'>, now = new Date()) {
  const {price} = currentPrice(product, now);
  return `${product.name}\nSKU ${product.sku}\n${formatMoney(price)}`;
}

/** The balances of the store of now first, then the others, each by warehouse code. */
export function sortBalances(rows: StockBalance[], storeId: string | null) {
  return [...rows].sort(
    (a, b) => Number(b.storeId === storeId) - Number(a.storeId === storeId) || a.warehouseCode.localeCompare(b.warehouseCode),
  );
}
