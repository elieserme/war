/**
 * Novo / editar produto ou serviço (/registry/products/new, /registry/products/:id): the form
 * and, for a saved product, the tabs Imagens, Estoque (balances by warehouse) and Histórico.
 */
import { useMemo, useState } from 'react';
import { TRACKING, TRACKING_HINT, type Tracking } from '@/api/lots';
import { zodResolver } from '@hookform/resolvers/zod';
import { useIsMutating, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Calculator, LoaderCircle, Trash2 } from '@/components/icons';
import { useForm } from 'react-hook-form';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { toast } from 'sonner';
import { api, ApiError } from '@/api/client';
import { flattenTree, useCategoryTree, useUnits } from '@/api/registers';
import { BrandPicker } from '@/components/erp/pickers';
import { useAuth } from '@/auth/auth-context';
import { applyApiErrors } from '@/lib/forms';
import { decimalText, formatDateTime, formatMoney, formatPercent, formatQuantity, parseDecimal, toNumber } from '@/shared/format';
import { cents, fromCents } from '@/api/sales';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Form, FormControl, FormField, FormItem, FormLabel, FormMessage } from '@/components/ui/form';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { AuditTimeline } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { DecimalField, FormSection, SelectField, SwitchField, TextareaField, TextField } from '@/components/erp/fields';
import { ServiceCodeField } from '@/components/erp/service-code-field';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { ProductImages } from './product-images';
import { KINDS, ORIGINS, Product, PRODUCT_FIELDS, productSchema, productToValues, ProductValues, StockBalance, valuesToBody } from './product-model';
import { useUnsavedChanges } from '@/hooks/use-unsaved-changes';

const TRACKING_OPTIONS = (Object.keys(TRACKING) as Tracking[]).map((value) => ({ value, label: TRACKING[value] }));

const SAVE_KEY = ['products', 'save'];

function ProductForm({ product, readOnly }: { product: Product | null; readOnly: boolean }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { can } = useAuth();
  const viewCost = can('products.view_cost');
  const [error, setError] = useState<string | null>(null);
  const units = useUnits();
  const tree = useCategoryTree();
  const categories = useMemo(() => flattenTree(tree.data ?? []), [tree.data]);
  const defaultUnit = units.data?.find((unit) => unit.code === 'UN')?.id;

  // The unit loads after the form: the default UN comes in without losing what was typed
  const values = useMemo(() => productToValues(product, product ? {} : { unitId: defaultUnit ?? '' }), [product, defaultUnit]);
  const form = useForm<ProductValues>({
    resolver: zodResolver(productSchema),
    mode: 'onTouched',
    values,
    resetOptions: { keepDirtyValues: true },
  });
  const { allowLeave } = useUnsavedChanges(!readOnly && form.formState.isDirty);
  const kind = form.watch('kind');
  const tracking = form.watch('tracking');
  const controlsStock = form.watch('controlsStock');
  const cost = parseDecimal(form.watch('costPrice'));
  const price = parseDecimal(form.watch('salePrice'));
  const markup = parseDecimal(form.watch('markupPercent'));
  const margin = cost && price && toNumber(price) > 0 ? ((toNumber(price) - toNumber(cost)) / toNumber(price)) * 100 : null;

  const applyMarkup = () => {
    if (!cost || !markup) return;
    // In cents, as the API computes: 1.005 * 100 is 100.49999999999999 in floats
    const value = Math.round(Number((cents(cost) * (1 + toNumber(markup) / 100)).toPrecision(15)));
    form.setValue('salePrice', decimalText(fromCents(value)), { shouldDirty: true, shouldValidate: true });
  };

  const save = useMutation({
    mutationKey: SAVE_KEY,
    mutationFn: (values: ProductValues) => {
      const body = valuesToBody(values, { viewCost });
      return product ? api.put<void>(`/products/${product.id}`, { ...body, id: product.id }).then(() => product.id) : api.post<Product>('/products', body).then((created) => created.id);
    },
    onSuccess: (id) => {
      allowLeave();
      toast.success(product ? 'Produto atualizado.' : 'Produto criado. Agora você pode enviar as imagens.');
      queryClient.invalidateQueries({ queryKey: ['products'] });
      navigate(product ? `/registry/products/${id}` : `/registry/products/${id}?tab=images`, { replace: !product });
    },
    onError: (e) => {
      if (e instanceof ApiError && e.status === 409 && !e.problem.code) {
        form.setError('sku', { type: 'server', message: 'Já existe um produto com este SKU ou código de barras.' });
        setError(null);
        return;
      }
      setError(applyApiErrors(form, e));
    },
  });

  const control = form.control;
  const disabled = readOnly;

  return (
    <Form {...form}>
      <form id="product-form" onSubmit={form.handleSubmit((values) => (setError(null), save.mutate(values)))} noValidate>
        <FormAlert message={error} onClose={() => setError(null)} />
        <Card className={error ? 'mt-5' : ''}>
          <CardContent className="p-5 lg:p-7.5">
            <fieldset disabled={disabled} className="contents">
              <FormSection title="Geral">
                <SelectField control={control} name="kind" label="Tipo" options={KINDS} disabled={disabled} />
                <SelectField
                  control={control}
                  name="unitId"
                  label="Unidade"
                  disabled={disabled}
                  options={(units.data ?? []).map((unit) => ({ value: unit.id, label: `${unit.code} — ${unit.description}` }))}
                />
                <TextField control={control} name="name" label="Nome" className="sm:col-span-2" />
                <TextField control={control} name="sku" label="SKU" description="O código interno, único na empresa." />
                <TextField control={control} name="barcode" label="Código de barras (GTIN)" inputMode="numeric" mask={(text) => text.replace(/\D/g, '').slice(0, 14)} />
                <SelectField
                  control={control}
                  name="categoryId"
                  label="Categoria"
                  empty="Sem categoria"
                  disabled={disabled}
                  options={categories.map((category) => ({ value: category.id, label: category.path }))}
                />
                <FormField
                  control={control}
                  name="brandId"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel>Marca</FormLabel>
                      <FormControl>
                        <BrandPicker value={field.value || null} onChange={(id) => field.onChange(id ?? '')} disabled={disabled} />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                <TextareaField control={control} name="description" label="Descrição" className="sm:col-span-2" disabled={disabled} />
                <TextField control={control} name="tags" label="Etiquetas" placeholder="lançamento, importado" description="Separadas por vírgula." className="sm:col-span-2" />
              </FormSection>

              <FormSection title="Preços" description={viewCost ? 'O markup sobre o custo sugere o preço de venda.' : undefined}>
                {viewCost && <DecimalField control={control} name="costPrice" label="Custo" prefix="R$" description={product?.averageCost ? `Custo médio: ${formatMoney(product.averageCost)}` : undefined} />}
                {viewCost && (
                  // At the top of the row, as the other fields; the button under a blank label, on the line of the input
                  <div className="flex items-start gap-2">
                    <DecimalField control={control} name="markupPercent" label="Markup (%)" className="grow" />
                    <div className="grid gap-2">
                      <span aria-hidden className="text-sm leading-none select-none">&nbsp;</span>
                      <Button type="button" variant="outline" onClick={applyMarkup} disabled={disabled || !cost || !markup} title="Calcular o preço pelo markup">
                        <Calculator /> Aplicar
                      </Button>
                    </div>
                  </div>
                )}
                <DecimalField
                  control={control}
                  name="salePrice"
                  label="Preço de venda"
                  prefix="R$"
                  description={viewCost && margin !== null ? `Margem de ${formatPercent(margin.toFixed(2))} sobre o preço.` : undefined}
                />
                <DecimalField control={control} name="promoPrice" label="Preço promocional" prefix="R$" />
                <TextField control={control} name="promoStartsAt" label="Promoção: início" type="datetime-local" />
                <TextField control={control} name="promoEndsAt" label="Promoção: fim" type="datetime-local" />
              </FormSection>

              {kind === 'product' && (
                <FormSection title="Estoque" description="Os saldos ficam na aba Estoque.">
                  <SwitchField control={control} name="controlsStock" label="Controla estoque" description="Baixa nas vendas e entra nas compras." className="sm:col-span-2" disabled={disabled} />
                  <DecimalField control={control} name="minStock" label="Estoque mínimo" />
                  <DecimalField control={control} name="maxStock" label="Estoque máximo" />
                  <TextField control={control} name="location" label="Localização" placeholder="Corredor 3, prateleira B" />
                  <SwitchField control={control} name="allowFraction" label="Venda fracionada" description="Aceita quantidades como 0,5." disabled={disabled} />
                  <SelectField
                    control={control}
                    name="tracking"
                    label="Rastreamento"
                    options={TRACKING_OPTIONS}
                    description={`${TRACKING_HINT[tracking]} Só muda com o estoque zerado.`}
                    className="sm:col-span-2"
                    disabled={disabled || !controlsStock}
                  />
                  <DecimalField control={control} name="weightKg" label="Peso (kg)" />
                  <DecimalField control={control} name="widthCm" label="Largura (cm)" />
                  <DecimalField control={control} name="heightCm" label="Altura (cm)" />
                  <DecimalField control={control} name="depthCm" label="Profundidade (cm)" />
                </FormSection>
              )}

              <FormSection title="Fiscal" description="Usados na emissão de notas.">
                {kind === 'product' ? (
                  <>
                    <TextField control={control} name="ncm" label="NCM" inputMode="numeric" mask={(text) => text.replace(/\D/g, '').slice(0, 8)} />
                    <TextField control={control} name="cest" label="CEST" inputMode="numeric" mask={(text) => text.replace(/\D/g, '').slice(0, 7)} />
                    <SelectField control={control} name="origin" label="Origem" options={ORIGINS} className="sm:col-span-2" disabled={disabled} />
                  </>
                ) : (
                  <ServiceCodeField
                    control={control}
                    name="serviceCode"
                    label="Código de serviço da NFS-e"
                    description="Da lista de serviços nacional (cTribNac). Usado na NFS-e das ordens de serviço."
                    className="sm:col-span-2"
                    disabled={disabled}
                  />
                )}
                <TextField control={control} name="cfopDefault" label="CFOP padrão" inputMode="numeric" mask={(text) => text.replace(/\D/g, '').slice(0, 4)} />
                <TextField control={control} name="cstCsosn" label="CST/CSOSN" maxLength={4} />
              </FormSection>

              <FormSection title="Outros">
                <TextField control={control} name="warrantyDays" label="Garantia (dias)" inputMode="numeric" mask={(text) => text.replace(/\D/g, '')} />
                <SwitchField control={control} name="active" label="Ativo" description="Inativos não aparecem nas vendas." disabled={disabled} />
              </FormSection>
            </fieldset>
          </CardContent>
        </Card>
      </form>
    </Form>
  );
}

function StockTab({ productId }: { productId: string }) {
  const { company } = useAuth();
  const query = useQuery({
    queryKey: ['products', company?.id, productId, 'stock'],
    queryFn: ({ signal }) => api.get<StockBalance[]>(`/products/${productId}/stock`, undefined, { signal }),
  });
  if (query.isLoading) return <Skeleton className="h-32 w-full" />;
  const rows = query.data ?? [];
  if (!rows.length) return <p className="py-8 text-center text-sm text-muted-foreground">Sem saldo em nenhum depósito.</p>;
  const total = rows.reduce((sum, row) => sum + toNumber(row.quantity), 0);
  return (
    <Card>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Depósito</TableHead>
            <TableHead className="text-end">Quantidade</TableHead>
            <TableHead className="text-end">Reservado</TableHead>
            <TableHead className="text-end">Disponível</TableHead>
            <TableHead>Última movimentação</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map((row) => (
            <TableRow key={row.warehouseId}>
              <TableCell>
                <span className="font-medium text-foreground">{row.warehouseName}</span> <span className="text-xs text-muted-foreground">{row.warehouseCode}</span>
              </TableCell>
              <TableCell className="text-end">
                {formatQuantity(row.quantity)}
                {row.minStock && toNumber(row.quantity) < toNumber(row.minStock) && (
                  <Badge variant="danger" className="ms-2">
                    abaixo do mínimo
                  </Badge>
                )}
              </TableCell>
              <TableCell className="text-end">{formatQuantity(row.reserved)}</TableCell>
              <TableCell className="text-end font-medium">{formatQuantity(row.available)}</TableCell>
              <TableCell>{formatDateTime(row.lastMovementAt)}</TableCell>
            </TableRow>
          ))}
          <TableRow>
            <TableCell className="font-medium">Total</TableCell>
            <TableCell className="text-end font-medium">{formatQuantity(total)}</TableCell>
            <TableCell colSpan={3} />
          </TableRow>
        </TableBody>
      </Table>
    </Card>
  );
}

export function ProductPage() {
  const { id } = useParams();
  const [params, setParams] = useSearchParams();
  const navigate = useNavigate();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const { can, company } = useAuth();
  const query = useQuery({
    queryKey: ['products', company?.id, id],
    queryFn: ({ signal }) => api.get<Product>(`/products/${id}`, undefined, { signal }),
    enabled: !!id,
  });
  const product = query.data ?? null;
  const editable = id ? can('products.update') : can('products.create');
  const tab = params.get('tab') ?? 'data';

  const remove = () =>
    product &&
    confirm({
      title: `Excluir ${product.name}?`,
      description: 'O produto vai para a lixeira e pode ser restaurado. Um produto com saldo em estoque ou usado em documentos abertos não pode ser excluído.',
      confirmLabel: 'Excluir',
      destructive: true,
      action: () => api.delete(`/products/${product.id}`),
    }).then((done) => {
      if (!done) return;
      toast.success('Produto excluído.');
      queryClient.invalidateQueries({ queryKey: ['products'] });
      navigate('/registry/products');
    });

  if (id && query.isLoading) {
    return (
      <div className="space-y-5">
        <Skeleton className="h-12 w-1/2" />
        <Skeleton className="h-96 w-full" />
      </div>
    );
  }
  if (id && !product) {
    return (
      <div>
        <PageToolbar title="Produto" />
        <FormAlert message="Produto não encontrado. Ele pode ter sido excluído." />
      </div>
    );
  }

  const actions = (
    <>
      {product && can('products.delete') && (
        <Button variant="outline" onClick={remove}>
          <Trash2 /> Excluir
        </Button>
      )}
      <Button asChild variant="outline">
        <Link to="/registry/products">{editable ? 'Cancelar' : 'Voltar'}</Link>
      </Button>
      {editable && (tab === 'data' || !product) && <SaveButton />}
    </>
  );

  const toolbar = (
    <PageToolbar
      title={product ? product.name : 'Novo produto ou serviço'}
      description={product && `${product.kind === 'service' ? 'Serviço' : 'Produto'} · SKU ${product.sku}`}
      actions={actions}
    />
  );

  if (!product) {
    return (
      <div>
        {toolbar}
        <ProductForm product={null} readOnly={!editable} />
      </div>
    );
  }

  return (
    <div>
      {toolbar}
      <Tabs value={tab} onValueChange={(value) => setParams(value === 'data' ? {} : { tab: value }, { replace: true })}>
        <TabsList variant="line" className="mb-5">
          <TabsTrigger value="data">Dados</TabsTrigger>
          <TabsTrigger value="images">Imagens</TabsTrigger>
          {product.kind === 'product' && can('stock.read') && <TabsTrigger value="stock">Estoque</TabsTrigger>}
          {can('products.audit') && <TabsTrigger value="history">Histórico</TabsTrigger>}
        </TabsList>
        {/* Kept mounted: what was typed survives a look at the other tabs */}
        <TabsContent value="data" forceMount className="data-[state=inactive]:hidden">
          <ProductForm key={product.id} product={product} readOnly={!editable} />
        </TabsContent>
        <TabsContent value="images">
          <Card>
            <CardContent className="p-5">
              <ProductImages product={product} />
            </CardContent>
          </Card>
        </TabsContent>
        <TabsContent value="stock">
          <StockTab productId={product.id} />
        </TabsContent>
        <TabsContent value="history">
          <Card>
            <CardContent className="p-5">
              <AuditTimeline resource="/products" id={product.id} labels={PRODUCT_FIELDS} />
            </CardContent>
          </Card>
        </TabsContent>
      </Tabs>
    </div>
  );
}

/** The submit of the form, outside of it (in the toolbar): form="product-form". */
function SaveButton() {
  const saving = useIsMutating({ mutationKey: SAVE_KEY }) > 0;
  return (
    <Button type="submit" form="product-form" disabled={saving}>
      {saving && <LoaderCircle className="size-4 animate-spin" />}
      Salvar
    </Button>
  );
}
