/**
 * The PDV (/pos, 06 §8.1): full screen, outside the app layout. Left: the search
 * (a barcode scanner types like a keyboard) and the grid of products by category. Right: the
 * customer, the cart and the totals. F2 search, F4 customer, F6 discount, F9 payment, Esc clears.
 */
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, CircleDollarSign, LoaderCircle, Minus, Plus, ShoppingCart, Store, Trash2 } from '@/components/icons';
import { BrandMark } from '@/components/erp/brand';
import { Link } from 'react-router';
import { api, ApiError, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import { flattenTree, useCategoryTree } from '@/api/registers';
import { discountPercentOf, fromCents, type SalesOrder, type SalesPayment } from '@/api/sales';
import { useMaxDiscountWithoutApproval } from '@/api/company-settings';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { decimalText, formatDateTime, formatMoney, parseDecimal } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Kbd } from '@/components/ui/kbd';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { useScrolling } from '@/hooks/use-scrolling';
import { FormAlert } from '@/components/erp/form-alert';
import { DiscountApprovalNotice, useDiscountApproval } from '@/components/erp/discount-approval';
import { CustomerPicker, ProductSearch, type ProductSearchHandle } from '@/components/erp/pickers';
import { LotsField } from '@/components/erp/lots-field';
import { defaultWarehouseOf, useWarehouses } from '@/api/stock';
import { SafeImage } from '@/components/erp/safe-image';
import { currentPrice, type Product } from '@/pages/registry/products/product-model';
import { OpenCashDialog, useCurrentCash } from '@/pages/sales/cash';
import { PaymentDialog } from '@/pages/sales/payment-dialog';
import { SaleDone } from '@/pages/sales/sale-done';
import { addProduct, draftToBody, emptyDraft, type SaleDraft, useSaleTotals } from '@/pages/sales/sale-draft';

const ALL = '__all__';

function ProductGrid({ categoryId, onPick }: { categoryId: string; onPick: (product: Product) => void }) {
  const { company } = useAuth();
  const query = useQuery({
    queryKey: ['products', company?.id, 'pos', categoryId],
    queryFn: ({ signal }) =>
      api.get<Product[]>('/products', { size: 48, active: 'true', sort: 'name', ...(categoryId === ALL ? {} : { categoryId }) }, { signal }),
  });
  if (query.isLoading) {
    return (
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-3 xl:grid-cols-4">
        {Array.from({ length: 8 }, (_, index) => (
          <Skeleton key={index} className="h-44" />
        ))}
      </div>
    );
  }
  if (!query.data?.length) return <p className="py-10 text-center text-sm text-muted-foreground">Nenhum produto nesta categoria.</p>;
  return (
    <div className="grid grid-cols-2 gap-3 sm:grid-cols-3 xl:grid-cols-4">
      {query.data.map((product) => {
        const { price, promo } = currentPrice(product);
        return (
          <button
            key={product.id}
            type="button"
            onClick={() => onPick(product)}
            className="group flex flex-col overflow-hidden rounded-xl border border-border bg-background text-start transition hover:border-primary hover:shadow-sm focus-visible:outline-2 focus-visible:outline-primary"
            aria-label={`Adicionar ${product.name}`}
          >
            <SafeImage src={product.imageThumbUrl ?? undefined} className="aspect-[4/3] w-full bg-muted object-cover" loading="lazy" />
            <div className="flex grow flex-col gap-1 p-3">
              <span className="line-clamp-2 text-sm font-medium text-foreground">{product.name}</span>
              <span className="text-xs text-muted-foreground">{product.sku}</span>
              <span className="mt-auto flex items-baseline gap-2">
                <span className="font-semibold text-foreground">{formatMoney(price)}</span>
                {promo && <span className="text-xs text-muted-foreground line-through">{formatMoney(product.salePrice)}</span>}
              </span>
            </div>
          </button>
        );
      })}
    </div>
  );
}

export function PosPage() {
  // The scrollbars of the categories, the products and the cart show only while they scroll
  const categoriesScrolling = useScrolling();
  const productsScrolling = useScrolling();
  const cartScrolling = useScrolling();
  const { user, can } = useAuth();
  const { stores, storeId, store, setStoreId } = useStore();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const search = useRef<ProductSearchHandle>(null);
  const discountInput = useRef<HTMLInputElement>(null);
  const [draft, setDraft] = useState<SaleDraft>(emptyDraft);
  const [category, setCategory] = useState(ALL);
  const [customerOpen, setCustomerOpen] = useState(false);
  const [paying, setPaying] = useState(false);
  const [cashOpen, setCashOpen] = useState(false);
  const [done, setDone] = useState<SalesOrder | null>(null);
  const tree = useCategoryTree();
  const roots = useMemo(() => flattenTree(tree.data ?? []).filter((item) => item.depth === 0), [tree.data]);
  const cash = useCurrentCash(storeId);
  const warehouses = useWarehouses();
  const { local, server, error: calcError, calculating } = useSaleTotals(draft, storeId, 'pos');
  const total = server ? Math.round(Number(server.total) * 100) : local.total;
  const discountPercent = discountPercentOf(local);
  const maxDiscount = useMaxDiscountWithoutApproval();
  const approval = useDiscountApproval();
  // The API also counts a price typed below the catalog (it answers discount_requires_approval)
  const [refused, setRefused] = useState(false);
  const aboveLimit = (refused || discountPercent > maxDiscount + 1e-9) && !can('sales.discount_override');
  // Above the limit, a manager's approval lets the sale go
  const overLimit = aboveLimit && !approval.token;

  // Without an open session the operator is asked once to open one
  const asked = useRef<string | null>(null);
  useEffect(() => {
    if (storeId && cash.isSuccess && !cash.data && can('cash_sessions.open') && asked.current !== storeId) {
      asked.current = storeId;
      setCashOpen(true);
    }
  }, [cash.isSuccess, cash.data, storeId, can]);

  const setItems = (update: (items: SaleDraft['items']) => SaleDraft['items']) => setDraft((current) => ({ ...current, items: update(current.items) }));
  const pick = (product: Product) => setItems((items) => addProduct(items, product));
  const changeQuantity = (key: string, delta: number) =>
    setItems((items) =>
      items.flatMap((item) => {
        if (item.key !== key) return [item];
        const next = (Number(parseDecimal(item.quantity)) || 0) + delta;
        return next <= 0 ? [] : [{ ...item, quantity: decimalText(String(next)) }];
      }),
    );

  const clear = useCallback(async () => {
    if (!draft.items.length && !draft.customer) return;
    const ok = await confirm({ title: 'Cancelar esta venda?', description: 'Os itens do carrinho serão removidos.', confirmLabel: 'Cancelar venda', destructive: true });
    if (ok) setDraft(emptyDraft());
  }, [confirm, draft.items.length, draft.customer]);

  const complete = useMutation({
    mutationFn: (payments: SalesPayment[]) =>
      api.post<SalesOrder>('/sales-orders', { ...draftToBody(draft, { storeId: storeId!, channel: 'pos' }), payments, complete: true, approvalToken: aboveLimit ? approval.token : undefined }),
    onSuccess: (order) => {
      setPaying(false);
      setDone(order);
      setDraft(emptyDraft());
      approval.clear();
      setRefused(false);
      invalidateAfter(queryClient, 'sale');
    },
    onError: (error) => {
      // Cash needs an open session: open it and pay again
      if (error instanceof ApiError && error.problem.code === 'discount_requires_approval') {
        setPaying(false);
        setRefused(true);
      }
      if (error instanceof ApiError && error.problem.code === 'cash_session_required') {
        setPaying(false);
        setCashOpen(true);
      }
    },
  });

  const canPay = !!storeId && draft.items.length > 0 && !calcError && !overLimit;
  const pay = useCallback(() => {
    if (!canPay) return;
    complete.reset();
    setPaying(true);
  }, [canPay, complete]);

  // The shortcuts of the PDV
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (paying || cashOpen || done) return;
      if (event.key === 'F2') {
        event.preventDefault();
        search.current?.focus();
      } else if (event.key === 'F4') {
        event.preventDefault();
        setCustomerOpen(true);
      } else if (event.key === 'F6') {
        event.preventDefault();
        discountInput.current?.focus();
        discountInput.current?.select();
      } else if (event.key === 'F9') {
        event.preventDefault();
        pay();
      } else if (event.key === 'Escape' && !customerOpen && !(event.target instanceof HTMLInputElement)) {
        clear();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [pay, clear, paying, cashOpen, done, customerOpen]);

  if (done) {
    return (
      <div className="flex min-h-screen w-full min-w-0 items-center justify-center bg-muted p-4">
        <SaleDone
          order={done}
          onNew={() => {
            setDone(null);
            setTimeout(() => search.current?.focus(), 0);
          }}
        />
      </div>
    );
  }

  return (
    <div className="flex h-screen w-screen flex-col overflow-hidden bg-muted">
      {/* Top bar */}
      <header className="flex h-14 shrink-0 items-center gap-3 border-b border-border bg-background px-4">
        <Button size="icon" asChild variant="ghost" aria-label="Voltar ao sistema">
          <Link to="/">
            <ArrowLeft />
          </Link>
        </Button>
        <BrandMark className="size-7" />
        <h1 className="text-base font-semibold text-foreground">PDV</h1>
        <div className="ms-auto flex items-center gap-3">
          {stores.length > 1 ? (
            <Select value={storeId ?? ''} onValueChange={(value) => setStoreId(value)}>
              <SelectTrigger size="sm" className="w-44" aria-label="Loja">
                <Store className="size-4" />
                <SelectValue placeholder="Escolha a loja" />
              </SelectTrigger>
              <SelectContent>
                {stores.map((item) => (
                  <SelectItem key={item.id} value={item.id}>
                    {item.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          ) : (
            <span className="text-sm text-muted-foreground">{store?.name}</span>
          )}
          {storeId &&
            (cash.data ? (
              <span className="hidden items-center gap-1.5 text-sm text-green-600 sm:flex" title={`Aberto em ${formatDateTime(cash.data.openedAt)}`}>
                <CircleDollarSign className="size-4" /> Caixa aberto
              </span>
            ) : (
              can('cash_sessions.open') &&
              !cash.isLoading && (
                <Button size="sm" variant="outline" onClick={() => setCashOpen(true)}>
                  <CircleDollarSign /> Abrir caixa
                </Button>
              )
            ))}
          <span className="hidden text-sm text-foreground md:inline">{user?.name}</span>
        </div>
      </header>

      <div className="flex min-h-0 grow flex-col lg:flex-row">
        {/* Products */}
        <section className="flex min-h-0 min-w-0 grow flex-col gap-3 p-4">
          <div className="flex items-center gap-2">
            <ProductSearch ref={search} onPick={pick} className="grow" autoFocus />
            <Kbd className="hidden sm:inline-flex">F2</Kbd>
          </div>
          <div className="scrollbar-on-scroll flex shrink-0 gap-2 overflow-x-auto pb-1" role="tablist" aria-label="Categorias" {...categoriesScrolling}>
            {[{ id: ALL, name: 'Todos' }, ...roots].map((item) => (
              <Button
                key={item.id}
                type="button"
                size="sm"
                role="tab"
                aria-selected={category === item.id}
                variant={category === item.id ? 'default' : 'outline'}
                className="shrink-0 rounded-full"
                onClick={() => setCategory(item.id)}
              >
                {item.name}
              </Button>
            ))}
          </div>
          <div className="scrollbar-on-scroll min-h-0 grow overflow-y-auto" {...productsScrolling}>
            <ProductGrid categoryId={category} onPick={pick} />
          </div>
        </section>

        {/* Cart */}
        <aside className="flex min-h-0 w-full shrink-0 flex-col border-border bg-background lg:w-[420px] lg:border-s" aria-label="Carrinho">
          <div className="flex items-center gap-2 border-b border-border p-4">
            <CustomerPicker value={draft.customer} onChange={(customer) => setDraft((current) => ({ ...current, customer }))} open={customerOpen} onOpenChange={setCustomerOpen} className="grow" />
            <Kbd className="hidden sm:inline-flex">F4</Kbd>
          </div>
          <div className="scrollbar-on-scroll min-h-0 grow overflow-y-auto" {...cartScrolling}>
            {draft.items.length === 0 ? (
              <div className="flex flex-col items-center gap-2 px-6 py-16 text-center text-sm text-muted-foreground">
                <ShoppingCart className="size-10 opacity-40" />
                Busque um produto ou leia o código de barras.
              </div>
            ) : (
              <ul className="divide-y divide-border">
                {draft.items.map((item, index) => {
                  const line = server?.items[index];
                  return (
                    <li key={item.key} className="flex gap-3 px-4 py-3" aria-label={item.name}>
                      <SafeImage src={item.imageThumbUrl ?? undefined} className="size-12 shrink-0 rounded-md border border-border object-cover" />
                      <div className="min-w-0 grow">
                        <div className="truncate text-sm font-medium text-foreground">{item.name}</div>
                        <div className="text-xs text-muted-foreground">
                          {formatMoney(parseDecimal(item.unitPrice))} {item.sku && `· ${item.sku}`}
                        </div>
                        <LotsField
                          productId={item.productId}
                          productName={item.name}
                          quantity={item.quantity}
                          lots={item.lots}
                          onChange={(lots) => setItems((items) => items.map((row) => (row.key === item.key ? { ...row, lots } : row)))}
                          mode="out"
                          warehouseId={defaultWarehouseOf(warehouses.data, storeId)}
                        />
                        <div className="mt-2 flex items-center gap-1">
                          <Button type="button" variant="outline" size="icon-sm" onClick={() => changeQuantity(item.key, -1)} aria-label="Menos um">
                            <Minus />
                          </Button>
                          <Input
                            value={item.quantity}
                            inputMode="decimal"
                            aria-label="Quantidade"
                            className="h-8 w-16 text-center"
                            onChange={(event) => setItems((items) => items.map((row) => (row.key === item.key ? { ...row, quantity: event.target.value } : row)))}
                          />
                          <Button type="button" variant="outline" size="icon-sm" onClick={() => changeQuantity(item.key, 1)} aria-label="Mais um">
                            <Plus />
                          </Button>
                          <Button type="button" variant="ghost" size="icon-sm" className="ms-auto" onClick={() => setItems((items) => items.filter((row) => row.key !== item.key))} aria-label="Remover o item">
                            <Trash2 />
                          </Button>
                        </div>
                      </div>
                      <div className="shrink-0 text-end text-sm font-semibold text-foreground">{formatMoney(line ? line.total : fromCents(local.items[index]?.total ?? 0))}</div>
                    </li>
                  );
                })}
              </ul>
            )}
          </div>

          {/* Totals */}
          <div className="space-y-3 border-t border-border p-4">
            <div className="flex items-center justify-between text-sm">
              <span className="text-muted-foreground">Subtotal</span>
              <span className="text-foreground">{formatMoney(server ? server.subtotal : fromCents(local.subtotal))}</span>
            </div>
            <div className="flex items-center justify-between gap-3 text-sm">
              <label htmlFor="pos-discount" className="flex items-center gap-2 text-muted-foreground">
                Desconto (R$) <Kbd className="hidden sm:inline-flex">F6</Kbd>
              </label>
              <Input
                id="pos-discount"
                ref={discountInput}
                inputMode="decimal"
                placeholder="0,00"
                className="h-8 w-28 text-end"
                value={draft.discount}
                onChange={(event) => setDraft((current) => ({ ...current, discountMode: 'amount', discount: event.target.value }))}
              />
            </div>
            {aboveLimit && <DiscountApprovalNotice limit={maxDiscount} approverName={approval.approverName} onAsk={approval.ask} />}
            {calcError && <FormAlert message={errorMessage(calcError)} />}
            <div className="flex items-end justify-between border-t border-dashed border-border pt-3">
              <span className="text-sm font-medium text-foreground">Total</span>
              <span className="flex items-center gap-2 text-2xl font-bold text-foreground" data-testid="pos-total">
                {calculating && <LoaderCircle className="size-4 animate-spin text-muted-foreground" />}
                {formatMoney(fromCents(total))}
              </span>
            </div>
            <div className="flex gap-2">
              <Button type="button" variant="outline" onClick={clear} disabled={!draft.items.length && !draft.customer}>
                Cancelar <Kbd className="ms-1 hidden sm:inline-flex">Esc</Kbd>
              </Button>
              <Button type="button" size="lg" className="grow" onClick={pay} disabled={!canPay}>
                Pagar <Kbd className="ms-1 hidden bg-primary-foreground/20 text-primary-foreground sm:inline-flex">F9</Kbd>
              </Button>
            </div>
            {!storeId && <p className="text-center text-xs text-muted-foreground">Escolha a loja da venda.</p>}
          </div>
        </aside>
      </div>

      {approval.dialog}
      <PaymentDialog
        open={paying}
        onOpenChange={setPaying}
        total={total}
        hasCustomer={!!draft.customer}
        pos
        pending={complete.isPending}
        error={complete.error ? errorMessage(complete.error) : null}
        onConfirm={(payments) => complete.mutate(payments)}
      />
      {storeId && <OpenCashDialog open={cashOpen} onOpenChange={setCashOpen} storeId={storeId} />}
    </div>
  );
}
