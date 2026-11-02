/** Cadastros > Produtos e serviços (06 §5): the grid with image, price and category. */
import { useMemo } from 'react';
import { ColumnDef } from '@tanstack/react-table';
import { Plus, Trash } from 'lucide-react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { flattenTree, useCategoryTree } from '@/api/registers';
import { useAuth } from '@/auth/auth-context';
import { formatMoney } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { DataGridColumnHeader } from '@/components/ui/data-grid-column-header';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group';
import { DataTable } from '@/components/erp/data-table';
import { SafeImage } from '@/components/erp/safe-image';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';
import { currentPrice, Product } from './product-model';

const ALL = '__all__';

export function ProductThumb({ product, className = 'size-10' }: { product: Pick<Product, 'imageThumbUrl' | 'name'>; className?: string }) {
  return <SafeImage src={product.imageThumbUrl ?? undefined} className={`${className} shrink-0 rounded-md border border-border object-cover`} loading="lazy" />;
}

export function ProductsPage() {
  const navigate = useNavigate();
  const { can } = useAuth();
  const [params, setParams] = useSearchParams();
  const tree = useCategoryTree();
  const categories = useMemo(() => flattenTree(tree.data ?? []), [tree.data]);
  const categoryName = useMemo(() => new Map(categories.map((category) => [category.id, category.path])), [categories]);

  const setFilter = (key: string, value: string | null) => {
    const copy = new URLSearchParams(params);
    if (value) copy.set(key, value);
    else copy.delete(key);
    copy.delete('page');
    setParams(copy);
  };

  const columns = useMemo<ColumnDef<Product>[]>(
    () => [
      {
        id: 'name',
        accessorKey: 'name',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Produto" />,
        cell: ({ row }) => (
          <div className="flex min-w-0 items-center gap-3">
            <ProductThumb product={row.original} />
            <div className="min-w-0">
              <div className="truncate font-medium text-mono">{row.original.name}</div>
              <div className="truncate text-xs text-muted-foreground">
                {row.original.sku}
                {row.original.barcode && ` · ${row.original.barcode}`}
              </div>
            </div>
          </div>
        ),
        size: 340,
        enableSorting: true,
      },
      {
        id: 'categoryId',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Categoria" />,
        cell: ({ row }) => <span className="text-sm">{(row.original.categoryId && categoryName.get(row.original.categoryId)) || '—'}</span>,
        size: 200,
        enableSorting: false,
      },
      {
        id: 'kind',
        accessorKey: 'kind',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Tipo" />,
        cell: ({ row }) => (
          <Badge variant={row.original.kind === 'service' ? 'info' : 'secondary'} appearance="light" size="sm">
            {row.original.kind === 'service' ? 'Serviço' : 'Produto'}
          </Badge>
        ),
        size: 100,
        enableSorting: true,
      },
      {
        id: 'salePrice',
        accessorKey: 'salePrice',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Preço" />,
        cell: ({ row }) => {
          const { price, promo } = currentPrice(row.original);
          return (
            <div className="text-end">
              <div className="font-medium text-mono">{formatMoney(price)}</div>
              {promo && <div className="text-xs text-muted-foreground line-through">{formatMoney(row.original.salePrice)}</div>}
            </div>
          );
        },
        size: 130,
        enableSorting: true,
        meta: { headerClassName: 'text-end' },
      },
      {
        id: 'active',
        accessorKey: 'active',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Situação" />,
        cell: ({ row }) => (
          <Badge variant={row.original.active ? 'success' : 'secondary'} appearance="light" size="sm">
            {row.original.active ? 'Ativo' : 'Inativo'}
          </Badge>
        ),
        size: 100,
        enableSorting: true,
      },
    ],
    [categoryName],
  );

  const kind = params.get('kind') ?? 'all';

  return (
    <div className="container pb-5">
      <PageToolbar
        actions={
          <>
            {can('products.trash') && (
              <Button asChild variant="outline">
                <Link to="/registry/products/trash">
                  <Trash /> Lixeira
                </Link>
              </Button>
            )}
            {can('products.create') && (
              <Button asChild>
                <Link to="/registry/products/new">
                  <Plus /> Novo
                </Link>
              </Button>
            )}
          </>
        }
      />
      <DataTable<Product>
        resource="/products"
        columns={columns}
        defaultSort="name"
        searchPlaceholder="Nome, SKU ou código de barras"
        onRowClick={(row) => navigate(`/registry/products/${row.id}`)}
        toolbar={
          <>
            <Select value={params.get('categoryId') ?? ALL} onValueChange={(value) => setFilter('categoryId', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-52" aria-label="Categoria">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Todas as categorias</SelectItem>
                {categories.map((category) => (
                  <SelectItem key={category.id} value={category.id}>
                    <span style={{ paddingInlineStart: category.depth * 12 }}>{category.name}</span>
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <ToggleGroup type="single" variant="outline" size="sm" value={kind} onValueChange={(value) => value && setFilter('kind', value === 'all' ? null : value)}>
              <ToggleGroupItem value="all">Todos</ToggleGroupItem>
              <ToggleGroupItem value="product">Produtos</ToggleGroupItem>
              <ToggleGroupItem value="service">Serviços</ToggleGroupItem>
            </ToggleGroup>
          </>
        }
      />
    </div>
  );
}
