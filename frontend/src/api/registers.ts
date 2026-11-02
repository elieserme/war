/**
 * The auxiliary registers the forms choose from (units, brands, categories), cached for the
 * session of the company (06 §10: 5 minutes) and shared by the screens.
 */
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { STALE } from '@/providers/query-provider';
import { api } from './client';

export interface Unit {
  id: string;
  code: string;
  description: string;
  decimals: number;
}

export interface Brand {
  id: string;
  name: string;
}

export interface Category {
  id: string;
  parentId: string | null;
  name: string;
  slug: string | null;
  description: string | null;
  sortOrder: number;
  active: boolean;
  imageUrl?: string | null;
  imageThumbUrl?: string | null;
}

export interface CategoryNode {
  data: Category;
  children: CategoryNode[];
}

/** A category of the tree with its path ("Celulares › Acessórios") and depth. */
export interface FlatCategory extends Category {
  path: string;
  depth: number;
}

export function flattenTree(nodes: CategoryNode[], parents: string[] = []): FlatCategory[] {
  return nodes.flatMap((node) => [
    { ...node.data, path: [...parents, node.data.name].join(' › '), depth: parents.length },
    ...flattenTree(node.children, [...parents, node.data.name]),
  ]);
}

function useRegister<T>(key: string, path: string, query: Record<string, string | number> = { page: 0, size: 500 }, permission?: string) {
  const { company, can } = useAuth();
  return useQuery({
    queryKey: [key, company?.id, 'options'],
    queryFn: ({ signal }) => api.page<T>(path, query, signal).then((page) => page.rows),
    staleTime: STALE.register,
    enabled: !permission || can(permission),
  });
}

export const useUnits = () => useRegister<Unit>('units', '/units', { page: 0, size: 500, sort: 'code' }, 'units.read');
export const useBrands = () => useRegister<Brand>('brands', '/brands', { page: 0, size: 500, sort: 'name' }, 'brands.read');

export function useCategoryTree() {
  const { company, can } = useAuth();
  return useQuery({
    queryKey: ['product-categories', company?.id, 'tree'],
    queryFn: ({ signal }) => api.get<CategoryNode[]>('/product-categories/tree', undefined, { signal }),
    staleTime: STALE.register,
    enabled: can('categories.read'),
  });
}
