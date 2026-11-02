import type { Category } from '@/api/registers';
import { TrashPage } from '@/components/erp/trash-page';

const describe = (category: Category) => ({ name: category.name, detail: category.description ?? undefined });

export function CategoryTrashPage() {
  return <TrashPage<Category> resource="/product-categories" title="Lixeira de categorias" backTo="/registry/categories" describe={describe} />;
}
