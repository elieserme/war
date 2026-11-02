import { TrashPage } from '@/components/erp/trash-page';
import { formatMoney } from '@/shared/format';
import type { Product } from './product-model';

const describe = (product: Product) => ({
  name: product.name,
  detail: `${product.kind === 'service' ? 'Serviço' : 'Produto'} · SKU ${product.sku} · ${formatMoney(product.salePrice)}`,
});

export function ProductTrashPage() {
  return <TrashPage<Product> resource="/products" title="Lixeira de produtos e serviços" backTo="/registry/products" describe={describe} />;
}
