/**
 * Estoque > Inventários (04 §11.4): a count of a warehouse (every product, a category or the
 * products chosen). Started, it takes the balances as expected; the counts are typed and saved
 * (PUT /items) as the shelves are counted; closing it adjusts the differences.
 */
import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { Ban, ClipboardCheck, LoaderCircle, Play, Plus, Save, Search, Trash2 } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { flattenTree, useCategoryTree } from '@/api/registers';
import { COUNT_SCOPE, COUNT_STATUS, type CountScope, type InventoryCount, type InventoryCountItem, useProductNames, useWarehouses, warehouseLabel } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { decimalText, formatDate, formatDateTime, formatQuantity, parseDecimal, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader } from '@/components/ui/card';
import { HistorySection } from '@/components/erp/audit-timeline';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Input } from '@/components/ui/input';
import { InputGroup, InputGroupAddon, InputGroupInput } from '@/components/ui/input-group';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { ProductSearch } from '@/components/erp/pickers';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { ReportButton } from '@/pages/reports/report-button';

export function CountsPage() {
  const navigate = useNavigate();
  const { can } = useAuth();
  const warehouses = useWarehouses();
  const columns = useMemo<ColumnDef<InventoryCount>[]>(
    () => [
      { id: 'number', accessorKey: 'code', header: ({ column }) => <DataTableColumnHeader column={column} title="Código" />, cell: ({ row }) => <span className="font-medium text-foreground">{row.original.code}</span>, size: 120, enableSorting: true },
      { id: 'createdAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Aberto em" />, cell: ({ row }) => formatDate(row.original.createdAt), size: 110 },
      { id: 'warehouseId', header: ({ column }) => <DataTableColumnHeader column={column} title="Depósito" />, cell: ({ row }) => warehouseLabel(warehouses.data, row.original.warehouseId), size: 200 },
      { id: 'scope', header: ({ column }) => <DataTableColumnHeader column={column} title="Abrangência" />, cell: ({ row }) => COUNT_SCOPE[row.original.scope], size: 170 },
      { id: 'closedAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Fechado em" />, cell: ({ row }) => formatDateTime(row.original.closedAt), size: 150 },
      { id: 'status', accessorKey: 'status', header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />, cell: ({ row }) => <StatusBadge status={row.original.status} label={COUNT_STATUS[row.original.status]} />, size: 130, enableSorting: true },
    ],
    [warehouses.data],
  );
  return (
    <div>
      <PageToolbar
        actions={
          can('stock.inventory') && (
            <Button asChild>
              <Link to="/inventory/counts/new">
                <Plus /> Novo inventário
              </Link>
            </Button>
          )
        }
      />
      <DataTable<InventoryCount> resource="/inventory-counts" columns={columns} defaultSort="-number" searchPlaceholder="Código ou observação" onRowClick={(row) => navigate(`/inventory/counts/${row.id}`)} />
    </div>
  );
}

export function CountFormPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const warehouses = useWarehouses();
  const tree = useCategoryTree();
  const categories = useMemo(() => flattenTree(tree.data ?? []), [tree.data]);
  const [warehouseId, setWarehouseId] = useState('');
  const [blind, setBlind] = useState(false);
  const [scope, setScope] = useState<CountScope>('full');
  const [categoryId, setCategoryId] = useState('');
  const [products, setProducts] = useState<{ id: string; name: string }[]>([]);
  const [notes, setNotes] = useState('');
  const save = useMutation({
    mutationFn: () =>
      api.post<InventoryCount>(blind ? '/inventory-counts/blind' : '/inventory-counts', {
        warehouseId,
        scope,
        categoryId: scope === 'category' ? categoryId : null,
        notes: notes.trim() || null,
        items: scope === 'selected' ? products.map((product) => ({ productId: product.id })) : [],
      }),
    onSuccess: (saved) => {
      queryClient.invalidateQueries({ queryKey: ['inventory-counts'] });
      toast.success(`Inventário ${saved.code} aberto.`);
      navigate(`/inventory/counts/${saved.id}`);
    },
  });
  const ready = !!warehouseId && (scope !== 'category' || !!categoryId) && (scope !== 'selected' || products.length > 0) && !save.isPending;

  return (
    <div>
      <PageToolbar
        title="Novo inventário"
        actions={
          <Button disabled={!ready} onClick={() => save.mutate()}>
            {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} Abrir inventário
          </Button>
        }
      />
      {save.error && (
        <div className="mb-5">
          <FormAlert message={errorMessage(save.error)} />
        </div>
      )}
      <Card className="max-w-2xl">
        <CardContent className="space-y-5 pt-5">
          <div className="space-y-2">
            <Label>Depósito</Label>
            <Select value={warehouseId} onValueChange={setWarehouseId}>
              <SelectTrigger aria-label="Depósito">
                <SelectValue placeholder="Escolha o depósito" />
              </SelectTrigger>
              <SelectContent>
                {(warehouses.data ?? []).map((warehouse) => (
                  <SelectItem key={warehouse.id} value={warehouse.id}>
                    {warehouse.name} ({warehouse.code})
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="space-y-2">
            <Label>O que contar</Label>
            <RadioGroup value={scope} onValueChange={(value) => setScope(value as CountScope)} className="gap-2.5">
              {(Object.entries(COUNT_SCOPE) as [CountScope, string][]).map(([value, label]) => (
                <div key={value} className="flex items-center gap-2">
                  <RadioGroupItem value={value} id={`scope-${value}`} />
                  <Label htmlFor={`scope-${value}`} className="font-normal">
                    {label}
                  </Label>
                </div>
              ))}
            </RadioGroup>
          </div>
          {scope === 'category' && (
            <div className="space-y-2">
              <Label>Categoria (e as de baixo)</Label>
              <Select value={categoryId} onValueChange={setCategoryId}>
                <SelectTrigger aria-label="Categoria">
                  <SelectValue placeholder="Escolha a categoria" />
                </SelectTrigger>
                <SelectContent>
                  {categories.map((category) => (
                    <SelectItem key={category.id} value={category.id}>
                      {category.path}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          )}
          {scope === 'selected' && (
            <div className="space-y-2">
              <ProductSearch onPick={(product) => !products.some((each) => each.id === product.id) && setProducts([...products, { id: product.id, name: product.name }])} />
              <ul className="divide-y divide-border rounded-md border border-border">
                {products.map((product) => (
                  <li key={product.id} className="flex items-center justify-between px-3 py-1.5 text-sm">
                    {product.name}
                    <Button variant="ghost" size="icon-sm" aria-label={`Remover ${product.name}`} onClick={() => setProducts(products.filter((each) => each.id !== product.id))}>
                      <Trash2 />
                    </Button>
                  </li>
                ))}
              </ul>
            </div>
          )}
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={blind} onChange={e => setBlind(e.target.checked)} />
            Contagem cega com aprovação antes do ajuste
          </label>
          <div className="space-y-2">
            <Label htmlFor="count-notes">Observação</Label>
            <Textarea id="count-notes" value={notes} onChange={(event) => setNotes(event.target.value)} />
          </div>
        </CardContent>
      </Card>
    </div>
  );
}

/** The lines typed that differ from the saved counts (only those go to PUT /items). */
export function changedCounts(items: Pick<InventoryCountItem, 'productId' | 'variantId' | 'countedQuantity'>[], typed: Record<string, string>) {
  const byProduct = new Map(items.map((item) => [item.variantId ?? item.productId, item]));
  return Object.entries(typed).flatMap(([productId, text]) => {
    const value = parseDecimal(text);
    if (value === null) return [];
    const row = byProduct.get(productId);
    const saved = row?.countedQuantity;
    return saved !== null && saved !== undefined && Number(saved) === Number(value) ? [] : [{ productId: row?.productId ?? productId, ...(row?.variantId ? { variantId: row.variantId } : {}), countedQuantity: value }];
  });
}

const COUNT_PAGE_SIZE = 100;

export function CountPage() {
  const { id } = useParams();
  const { can, company } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const warehouses = useWarehouses();
  const key = ['inventory-counts', company?.id, id];
  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => api.get<InventoryCount>(`/inventory-counts/${id}`, undefined, { signal }) });
  const count = query.data;
  const productIds = useMemo(() => count?.items.map((item) => item.productId) ?? [], [count?.items]);
  const names = useProductNames(productIds);
  const [reason, setReason] = useState('');
  const [typed, setTyped] = useState<Record<string, string>>({});
  const [extra, setExtra] = useState<{ id: string; name: string }[]>([]);
  const [filter, setFilter] = useState('');
  const [page, setPage] = useState(0);

  const changed = (next: InventoryCount, message?: string) => {
    queryClient.setQueryData(key, next);
    queryClient.invalidateQueries({ queryKey: ['inventory-counts'] });
    if (message) toast.success(message);
  };
  const action = useMutation({
    mutationFn: (name: 'start' | 'close' | 'submit' | 'approve' | 'recount') => api.post<InventoryCount>(`/inventory-counts/${id}/${name}`, name === 'submit' ? { notes: reason } : undefined),
    onSuccess: (next, name) => {
      if (name === 'recount') { setTyped({}); setReason(''); }
      changed(next, name === 'submit' ? 'Contagem enviada para aprovação.' : name === 'recount' ? 'Recontagem iniciada.' : name === 'start' ? 'Contagem iniciada: os saldos foram registrados.' : 'Inventário fechado: diferenças ajustadas.');
      if (name === 'close' || name === 'approve') queryClient.invalidateQueries({ predicate: (each) => String(each.queryKey[0]).startsWith('stock') });
    },
    onError: (error) => toast.error(errorMessage(error)),
  });
  const pending = useMemo(() => (count ? changedCounts(count.items, typed) : []), [count, typed]);
  const saveCounts = useMutation({
    mutationFn: () => api.put<InventoryCount>(`/inventory-counts/${id}/items`, { items: pending }),
    onSuccess: (next) => {
      changed(next, `${pending.length} contage${pending.length === 1 ? 'm salva' : 'ns salvas'}.`);
      setTyped({});
      setExtra([]);
    },
    onError: (error) => toast.error(errorMessage(error)),
  });

  const rows = useMemo(() => {
    if (!count) return [];
    const existingIds = new Set(count.items.map((item) => item.productId));
    return [
      ...count.items.map((item) => ({ ...item, name: names.get(item.productId)?.name ?? '…', sku: names.get(item.productId)?.sku ?? '' })),
      ...extra
        .filter((product) => !existingIds.has(product.id))
        .map((product) => ({
          productId: product.id,
          variantId: undefined,
          name: product.name,
          sku: '',
          expectedQuantity: null,
          countedQuantity: null,
          difference: null,
          countedBy: null,
          countedAt: null,
        })),
    ];
  }, [count, names, extra]);
  const shown = useMemo(() => {
    const q = filter.trim().toLowerCase();
    return q ? rows.filter((row) => `${row.name} ${row.sku}`.toLowerCase().includes(q)) : rows;
  }, [rows, filter]);
  const countedRows = useMemo(() => (count ? count.items.filter((item) => item.countedQuantity !== null) : []), [count]);
  const differences = useMemo(
    () => countedRows.filter((item) => item.expectedQuantity !== null && toNumber(item.countedQuantity) !== toNumber(item.expectedQuantity)),
    [countedRows],
  );
  const pageCount = Math.max(1, Math.ceil(shown.length / COUNT_PAGE_SIZE));
  const safePage = Math.min(page, pageCount - 1);
  const visibleRows = useMemo(
    () => (shown.length > COUNT_PAGE_SIZE ? shown.slice(safePage * COUNT_PAGE_SIZE, (safePage + 1) * COUNT_PAGE_SIZE) : shown),
    [shown, safePage],
  );

  if (query.isLoading) return <Skeleton className="h-96" />;
  if (!count) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;

  const manage = can('stock.inventory');
  const counting = count.status === 'counting';

  const close = () =>
    confirm({
      title: `Fechar ${count.code}?`,
      description: `${countedRows.length} de ${count.items.length} produtos contados, ${differences.length} com diferença. Os não contados ficam como estão; as diferenças viram movimentações de inventário.`,
      confirmLabel: 'Fechar e ajustar',
      action: () => action.mutateAsync('close').then(() => undefined),
    });

  return (
    <div>
      <PageToolbar
        title={
          <span className="flex items-center gap-3">
            {count.code} <StatusBadge status={count.status} label={COUNT_STATUS[count.status]} />
          </span>
        }
        description={`${warehouseLabel(warehouses.data, count.warehouseId)} · ${COUNT_SCOPE[count.scope]}`}
        actions={<ReportButton report="inventory-count-sheet" values={{ countId: count.id }} label="Folha de contagem" />}
      />
      {count.blind && counting && <p>Contagem cega. Registre todos os itens, inclusive os de saldo zero.</p>}
      {count.status === 'pending_approval' && <div className="mb-4 space-y-2">
        <p>Justificativa · {count.notes}</p>
        {manage && can('stock.adjust') && <>
          <Button disabled={action.isPending} onClick={() => confirm({
            title: 'Aprovar inventário?', description: 'As diferenças serão aplicadas ao estoque.',
            confirmLabel: 'Aprovar e ajustar', action: () => action.mutateAsync('approve').then(() => undefined),
          })}>Aprovar e ajustar</Button>
          <Button variant="outline" disabled={action.isPending} onClick={() => confirm({
            title: 'Solicitar recontagem?', description: 'As quantidades digitadas serão limpas para uma nova contagem.',
            confirmLabel: 'Recontar', action: () => action.mutateAsync('recount').then(() => undefined),
          })}>Solicitar recontagem</Button>
        </>}
      </div>}
      {manage && (count.status === 'open' || counting) && (
        <div className="mb-5 flex flex-wrap gap-2">
          {count.status === 'open' && (
            <Button disabled={action.isPending} onClick={() => action.mutate('start')}>
              <Play /> Iniciar contagem
            </Button>
          )}
          {counting && (
            <>
              <Button variant="outline" disabled={!pending.length || saveCounts.isPending} onClick={() => saveCounts.mutate()}>
                {saveCounts.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} Salvar contagens{pending.length ? ` (${pending.length})` : ''}
              </Button>
              {count.blind ? <>
                <Input aria-label="Justificativa" placeholder="Justificativa da contagem" maxLength={500}
                  value={reason} onChange={e => setReason(e.target.value)} />
                <Button disabled={!!pending.length || !countedRows.length || countedRows.length !== count.items.length ||
                  action.isPending || reason.trim().length < 5} onClick={() => action.mutate('submit')}>Enviar para aprovação</Button>
              </> : <Button disabled={!!pending.length || !countedRows.length || action.isPending} onClick={close} title={pending.length ? 'Salve as contagens antes de fechar' : undefined}>
                <ClipboardCheck /> Fechar inventário
              </Button>}
            </>
          )}
          <Button
            variant="ghost"
            className="text-destructive"
            onClick={() =>
              confirm({
                title: `Cancelar ${count.code}?`,
                description: 'Nada é ajustado.',
                confirmLabel: 'Cancelar inventário',
                destructive: true,
                action: () => api.post<InventoryCount>(`/inventory-counts/${id}/cancel`).then((next) => changed(next, 'Inventário cancelado.')),
              })
            }
          >
            <Ban /> Cancelar
          </Button>
        </div>
      )}
      {count.status === 'open' && (
        <div className="mb-5">
          <FormAlert variant="info" message="Ao iniciar, o saldo de cada produto é registrado como o esperado. Inicie quando for começar a contar." />
        </div>
      )}

      <Card>
        {counting && (
          <CardHeader className="flex-wrap gap-3">
            <InputGroup className="w-full sm:w-72">
              <InputGroupAddon>
                <Search />
              </InputGroupAddon>
              <InputGroupInput
                placeholder="Filtrar produtos"
                value={filter}
                onChange={(event) => {
                  setFilter(event.target.value);
                  setPage(0);
                }}
              />
            </InputGroup>
            <div className="flex items-center gap-4 text-sm text-muted-foreground">
              <span>
                {countedRows.length}/{count.items.length} contados
              </span>
              {!(count.blind && counting) && <span className={cn(differences.length && 'text-amber-600')}>{differences.length} com diferença</span>}
            </div>
            {manage && (
              <ProductSearch className="w-full sm:w-80" placeholder="Achou outro produto? Busque aqui" onPick={(product) => !rows.some((row) => row.productId === product.id) && setExtra([...extra, { id: product.id, name: product.name }])} />
            )}
          </CardHeader>
        )}
        {rows.length === 0 ? (
          <CardContent className="py-10 text-center text-sm text-muted-foreground">{count.status === 'open' ? 'Os produtos entram ao iniciar a contagem.' : 'Nenhum produto.'}</CardContent>
        ) : (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Produto</TableHead>
                <TableHead className="w-28 text-end">Esperado</TableHead>
                <TableHead className="w-36 text-end">Contado</TableHead>
                <TableHead className="w-28 text-end">Diferença</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {visibleRows.map((row) => {
                const text = typed[row.variantId ?? row.productId] ?? (row.countedQuantity === null ? '' : decimalText(String(Number(row.countedQuantity))));
                const value = parseDecimal(text);
                const difference = value === null || row.expectedQuantity === null ? null : Number(value) - toNumber(row.expectedQuantity);
                return (
                  <TableRow key={row.variantId ?? row.productId} aria-label={row.name}>
                    <TableCell>
                      <div className="font-medium text-foreground">{row.name}</div>
                      <div className="text-xs text-muted-foreground">{row.sku}</div>
                    </TableCell>
                    <TableCell className="text-end text-muted-foreground">{row.expectedQuantity === null ? '—' : formatQuantity(row.expectedQuantity)}</TableCell>
                    <TableCell className="text-end">
                      {counting && manage ? (
                        <Input
                          className="h-8 text-end"
                          inputMode="decimal"
                          aria-label={`Contado de ${row.name}`}
                          value={text}
                          onChange={(event) => setTyped((prev) => ({ ...prev, [row.variantId ?? row.productId]: event.target.value }))}
                        />
                      ) : (
                        formatQuantity(row.countedQuantity)
                      )}
                    </TableCell>
                    <TableCell className={cn('text-end font-medium', difference !== null && difference > 0 && 'text-green-600', difference !== null && difference < 0 && 'text-red-600')}>
                      {difference === null ? '—' : `${difference > 0 ? '+' : ''}${formatQuantity(difference)}`}
                    </TableCell>
                  </TableRow>
                );
              })}
            </TableBody>
          </Table>
        )}
        {pageCount > 1 && (
          <div className="flex items-center justify-between border-t border-border px-4 py-3 text-sm text-muted-foreground">
            <span>
              Página {safePage + 1} de {pageCount} ({shown.length} produtos)
            </span>
            <div className="flex gap-2">
              <Button variant="outline" size="sm" disabled={safePage === 0} onClick={() => setPage((p) => Math.max(0, p - 1))}>
                Anterior
              </Button>
              <Button variant="outline" size="sm" disabled={safePage >= pageCount - 1} onClick={() => setPage((p) => Math.min(pageCount - 1, p + 1))}>
                Próxima
              </Button>
            </div>
          </div>
        )}
      </Card>
      {count.notes && <p className="mt-4 whitespace-pre-line text-sm text-muted-foreground">{count.notes}</p>}
      <HistorySection className="mt-5" resource="/inventory-counts" id={count.id!} />
    </div>
  );
}
