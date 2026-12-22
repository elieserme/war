/**
 * Nova venda / orçamento and the edit of an order (/sales/new, /sales/new?type=quote,
 * /sales/orders/:id/edit; 06 §5): the customer, the items, the
 * discounts, freight, conditions and notes, with the totals of the server beside them.
 * Saved as a draft or a quote, or completed at once with the payment.
 */
import { ReactNode, useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle, Save, Send, Trash2, Wallet } from '@/components/icons';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import { discountPercentOf, EDITABLE, fromCents, type SalesOrder, type SalesPayment, usePaymentTerms } from '@/api/sales';
import { useLoadedCompanySettings, useMaxDiscountWithoutApproval } from '@/api/company-settings';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { formatMoney, parseDecimal, today } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group';
import { useUserNames } from '@/components/erp/audit-timeline';
import { FormAlert } from '@/components/erp/form-alert';
import { DiscountApprovalNotice, useDiscountApproval } from '@/components/erp/discount-approval';
import { LotsField } from '@/components/erp/lots-field';
import { defaultWarehouseOf, useWarehouses } from '@/api/stock';
import { CustomerPicker, ProductSearch } from '@/components/erp/pickers';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { PaymentDialog } from './payment-dialog';
import { addProduct, draftToBody, type DraftItem, emptyDraft, orderToDraft, type SaleDraft, useSaleTotals } from './sale-draft';
import { useDraftChanged, useUnsavedChanges } from '@/hooks/use-unsaved-changes';

const NONE = '__none__';

function Field({ label, htmlFor, children }: { label: string; htmlFor?: string; children: ReactNode }) {
  return (
    <div className="space-y-2">
      <Label htmlFor={htmlFor}>{label}</Label>
      {children}
    </div>
  );
}

/** The 422 of the server on a line ("items[2].quantity") or on the order. */
function errorsOf(error: unknown): { items: Record<number, string>; general: string | null } {
  const items: Record<number, string> = {};
  if (!(error instanceof ApiError)) return { items, general: error ? errorMessage(error) : null };
  const leftover: string[] = [];
  for (const [path, messages] of Object.entries(error.fieldErrors)) {
    const match = /^items\[(\d+)\]/.exec(path);
    if (match) items[Number(match[1])] = messages[0];
    else leftover.push(messages[0]);
  }
  return { items, general: leftover[0] ?? (Object.keys(items).length ? null : errorMessage(error)) };
}

export function SaleFormPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { can, company, user } = useAuth();
  const { stores, storeId: chosenStore } = useStore();
  const queryClient = useQueryClient();
  const users = useUserNames();
  const terms = usePaymentTerms(can('payment_terms.read'));
  const quote = params.get('type') === 'quote';

  const existing = useQuery({
    queryKey: ['sales-orders', company?.id, id],
    queryFn: ({ signal }) => api.get<SalesOrder>(`/sales-orders/${id}`, undefined, { signal }),
    enabled: !!id,
  });
  const order = existing.data;
  // A new quote waits for the company settings (its validity)
  const settings = useLoadedCompanySettings();
  const newDraft = (days: number): SaleDraft => ({ ...emptyDraft(), validUntil: quote ? today(days) : '' });
  const [draft, setDraft] = useState<SaleDraft | null>(() => (id || !settings ? null : newDraft(settings.quoteValidityDays)));
  const { allowLeave } = useUnsavedChanges(useDraftChanged(draft));
  const [storeId, setStoreId] = useState<string | null>(chosenStore ?? (stores.length === 1 ? stores[0].id : null));
  const [paying, setPaying] = useState(false);

  useEffect(() => {
    if (order && !draft) {
      setDraft(orderToDraft(order));
      setStoreId(order.storeId);
    }
  }, [order, draft]);
  useEffect(() => {
    if (!id && !draft && settings) setDraft(newDraft(settings.quoteValidityDays));
    // eslint-disable-next-line react-hooks/exhaustive-deps -- newDraft follows quote, fixed per page
  }, [id, draft, settings]);
  useEffect(() => {
    if (!id && !storeId && chosenStore) setStoreId(chosenStore);
  }, [id, storeId, chosenStore]);

  const warehouses = useWarehouses();
  const warehouseId = order?.warehouseId ?? defaultWarehouseOf(warehouses.data, storeId);
  const safeDraft = draft ?? emptyDraft();
  const channel = order?.channel ?? 'counter';
  const { local, server, error: calcError, calculating } = useSaleTotals(safeDraft, storeId, channel);
  const totals = server
    ? { subtotal: server.subtotal, discount: server.discountAmount, freight: server.freightAmount, other: server.otherAmount, total: server.total }
    : { subtotal: fromCents(local.subtotal), discount: fromCents(local.discount), freight: safeDraft.freight || '0', other: safeDraft.other || '0', total: fromCents(local.total) };
  const totalCents = Math.round(Number(totals.total) * 100);
  const maxDiscount = useMaxDiscountWithoutApproval();
  const approval = useDiscountApproval();
  // The API also counts a price typed below the catalog (it answers discount_requires_approval)
  const [refused, setRefused] = useState(false);
  const aboveLimit = (refused || discountPercentOf(local) > maxDiscount + 1e-9) && !can('sales.discount_override');
  // Above the limit, a manager's approval lets the sale go
  const overLimit = aboveLimit && !approval.token;

  const set = <K extends keyof SaleDraft>(key: K, value: SaleDraft[K]) => setDraft((current) => (current ? { ...current, [key]: value } : current));
  const setItem = (key: string, patch: Partial<DraftItem>) => set('items', safeDraft.items.map((item) => (item.key === key ? { ...item, ...patch } : item)));

  const save = useMutation({
    mutationFn: ({ status, payments }: { status?: 'draft' | 'quote'; payments?: SalesPayment[] }) => {
      const body = { ...draftToBody(safeDraft, { storeId: storeId!, channel }), approvalToken: aboveLimit ? approval.token : undefined };
      if (id) return api.put<void>(`/sales-orders/${id}`, body).then(() => order!);
      return api.post<SalesOrder>('/sales-orders', payments ? { ...body, payments, complete: true } : { ...body, status });
    },
    onSuccess: (saved, { payments }) => {
      allowLeave();
      invalidateAfter(queryClient, 'sale');
      setPaying(false);
      toast.success(payments ? `Venda ${saved.code} concluída.` : id ? 'Venda salva.' : `${saved.status === 'quote' ? 'Orçamento' : 'Venda'} ${saved.code} criado.`);
      navigate(`/sales/orders/${saved.id}`);
    },
    onError: (error) => {
      if (error instanceof ApiError && error.problem.code === 'discount_requires_approval') {
        setPaying(false);
        setRefused(true);
      }
    },
  });
  // The payment of an existing order is done on its page
  const errors = errorsOf(save.error && !paying ? save.error : calcError);

  if (id && existing.isLoading) return <Skeleton className="h-96" />;
  if (id && order && !EDITABLE.includes(order.status)) {
    return (
      <div>
        <FormAlert message="Esta venda não pode mais ser alterada." />
      </div>
    );
  }
  if (!draft) return existing.error ? <div><FormAlert message={errorMessage(existing.error)} /></div> : null;

  const title = id ? `Editar ${order?.code ?? ''}` : quote ? 'Novo orçamento' : 'Nova venda';
  const ready = !!storeId && draft.items.length > 0 && !overLimit && !save.isPending;

  return (
    <div>
      <PageToolbar
        title={title}
        actions={
          <>
            {!id && !quote && (
              <Button type="button" variant="outline" disabled={!ready} onClick={() => save.mutate({ status: 'draft' })}>
                <Save /> Salvar rascunho
              </Button>
            )}
            {!id && (
              <Button type="button" variant={quote ? 'default' : 'outline'} disabled={!ready} onClick={() => save.mutate({ status: 'quote' })}>
                <Send /> Salvar orçamento
              </Button>
            )}
            {id && (
              <Button type="button" disabled={!ready} onClick={() => save.mutate({})}>
                {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} Salvar
              </Button>
            )}
            {!id && !quote && can('sales.complete') && (
              <Button
                type="button"
                disabled={!ready || !!calcError}
                onClick={() => {
                  save.reset();
                  setPaying(true);
                }}
              >
                <Wallet /> Concluir venda
              </Button>
            )}
          </>
        }
      />

      <div className="grid items-start gap-5 lg:grid-cols-[1fr_340px]">
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Cliente</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4 md:grid-cols-2">
              <Field label="Cliente">
                <CustomerPicker value={draft.customer} onChange={(customer) => setDraft({ ...draft, customer, anonymousCustomer: undefined })} />
              </Field>
              {!id && stores.length > 1 && (
                <Field label="Loja">
                  <Select value={storeId ?? ''} onValueChange={setStoreId}>
                    <SelectTrigger aria-label="Loja">
                      <SelectValue placeholder="Escolha a loja" />
                    </SelectTrigger>
                    <SelectContent>
                      {stores.map((store) => (
                        <SelectItem key={store.id} value={store.id}>
                          {store.name}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                </Field>
              )}
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>Itens</CardTitle>
            </CardHeader>
            <CardContent className="space-y-4">
              <ProductSearch onPick={(product) => set('items', addProduct(draft.items, product))} />
              {draft.items.length === 0 ? (
                <p className="py-6 text-center text-sm text-muted-foreground">Nenhum item. Busque um produto acima.</p>
              ) : (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Produto</TableHead>
                      <TableHead className="w-24 text-end">Qtd.</TableHead>
                      <TableHead className="w-32 text-end">Preço</TableHead>
                      <TableHead className="w-24 text-end">Desc. %</TableHead>
                      <TableHead className="w-28 text-end">Total</TableHead>
                      <TableHead className="w-10" />
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {draft.items.map((item, index) => (
                      <TableRow key={item.key} aria-label={item.name}>
                        <TableCell>
                          <div className="font-medium text-foreground">{item.name}</div>
                          {item.sku && <div className="text-xs text-muted-foreground">{item.sku}</div>}
                          <LotsField
                            productId={item.productId}
                            productName={item.name}
                            quantity={item.quantity}
                            lots={item.lots}
                            onChange={(lots) => setItem(item.key, { lots })}
                            mode="out"
                            warehouseId={warehouseId}
                          />
                          {errors.items[index] && <div className="text-xs text-destructive">{errors.items[index]}</div>}
                        </TableCell>
                        <TableCell>
                          <Input className="h-8 text-end" inputMode="decimal" aria-label="Quantidade" value={item.quantity} onChange={(event) => setItem(item.key, { quantity: event.target.value })} />
                        </TableCell>
                        <TableCell>
                          <Input className="h-8 text-end" inputMode="decimal" aria-label="Preço" value={item.unitPrice} onChange={(event) => setItem(item.key, { unitPrice: event.target.value })} />
                        </TableCell>
                        <TableCell>
                          {item.discountAmount && <Button type="button" variant="outline" size="sm" onClick={() => setItem(item.key, { discountAmount: undefined })}>
                            Remover desconto de {formatMoney(item.discountAmount)}
                          </Button>}
                          <Input disabled={!!item.discountAmount} className="h-8 text-end" inputMode="decimal" aria-label="Desconto do item (%)" placeholder="0" value={item.discountPercent} onChange={(event) => setItem(item.key, { discountPercent: event.target.value })} />
                        </TableCell>
                        <TableCell className="text-end font-medium text-foreground">{formatMoney(server?.items[index]?.total ?? fromCents(local.items[index]?.total ?? 0))}</TableCell>
                        <TableCell>
                          <Button type="button" variant="ghost" size="icon-sm" onClick={() => set('items', draft.items.filter((row) => row.key !== item.key))} aria-label="Remover o item">
                            <Trash2 />
                          </Button>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>Condições</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4 md:grid-cols-2">
              {can('payment_terms.read') && <Field label="Condição de pagamento">
                <Select value={draft.paymentTermId || NONE} onValueChange={(value) => set('paymentTermId', value === NONE ? '' : value)}>
                  <SelectTrigger aria-label="Condição de pagamento"><SelectValue /></SelectTrigger>
                  <SelectContent>
                    <SelectItem value={NONE}>Sem condição definida</SelectItem>
                    {draft.paymentTermId && !terms.data?.some((term) => term.active !== false && term.id === draft.paymentTermId) &&
                      <SelectItem value={draft.paymentTermId}>Condição salva</SelectItem>}
                    {terms.data?.filter((term) => term.active !== false).map((term) =>
                      <SelectItem key={term.id} value={term.id}>{term.name}</SelectItem>)}
                  </SelectContent>
                </Select>
                <p className="text-xs text-muted-foreground">Confira e aplique as parcelas ao concluir com crediário ou boleto.</p>
              </Field>}
              <Field label="Previsão de entrega" htmlFor="delivery-date">
                <Input id="delivery-date" type="date" min={draft.issueDate || today()} value={draft.deliveryDate ?? ''} onChange={(event) => set('deliveryDate', event.target.value)} />
              </Field>
              {can('users.read') && (
                <Field label="Vendedor">
                  <Select value={draft.sellerId || NONE} onValueChange={(value) => set('sellerId', value === NONE ? '' : value)}>
                    <SelectTrigger aria-label="Vendedor">
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value={NONE}>{user?.name ? `${user.name} (eu)` : 'Quem salvar'}</SelectItem>
                      {[...users.entries()]
                        .filter(([userId]) => userId !== user?.id)
                        .map(([userId, name]) => (
                          <SelectItem key={userId} value={userId}>
                            {name}
                          </SelectItem>
                        ))}
                    </SelectContent>
                  </Select>
                </Field>
              )}
              {(quote || order?.status === 'quote') && (
                <Field label="Válido até" htmlFor="valid-until">
                  <Input id="valid-until" type="date" min={today()} value={draft.validUntil} onChange={(event) => set('validUntil', event.target.value)} />
                </Field>
              )}
              <Field label="Desconto geral">
                <div className="flex gap-2">
                  <ToggleGroup type="single" variant="outline" value={draft.discountMode} onValueChange={(value) => value && set('discountMode', value as SaleDraft['discountMode'])}>
                    <ToggleGroupItem value="amount" aria-label="Em reais">
                      R$
                    </ToggleGroupItem>
                    <ToggleGroupItem value="percent" aria-label="Em percentual">
                      %
                    </ToggleGroupItem>
                  </ToggleGroup>
                  <Input inputMode="decimal" aria-label="Desconto geral" placeholder="0" value={draft.discount} onChange={(event) => set('discount', event.target.value)} />
                </div>
              </Field>
              <div className="grid grid-cols-2 gap-4">
                <Field label="Frete (R$)" htmlFor="freight">
                  <Input id="freight" inputMode="decimal" placeholder="0,00" value={draft.freight} onChange={(event) => set('freight', event.target.value)} />
                </Field>
                <Field label="Outros (R$)" htmlFor="other">
                  <Input id="other" inputMode="decimal" placeholder="0,00" value={draft.other} onChange={(event) => set('other', event.target.value)} />
                </Field>
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>Observações</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4 md:grid-cols-2">
              <Field label="Observações (saem na impressão)" htmlFor="notes">
                <Textarea id="notes" rows={3} value={draft.notes} onChange={(event) => set('notes', event.target.value)} />
              </Field>
              <Field label="Observações internas" htmlFor="internal-notes">
                <Textarea id="internal-notes" rows={3} value={draft.internalNotes} onChange={(event) => set('internalNotes', event.target.value)} />
              </Field>
            </CardContent>
          </Card>
        </div>

        <Card className="lg:sticky lg:top-5">
          <CardHeader>
            <CardTitle>Resumo</CardTitle>
          </CardHeader>
          <CardContent className="space-y-2 text-sm">
            <div className="flex justify-between">
              <span className="text-muted-foreground">Itens</span>
              <span className="text-foreground">{draft.items.length}</span>
            </div>
            <div className="flex justify-between">
              <span className="text-muted-foreground">Subtotal</span>
              <span className="text-foreground">{formatMoney(totals.subtotal)}</span>
            </div>
            {Number(totals.discount) > 0 && (
              <div className="flex justify-between">
                <span className="text-muted-foreground">Descontos</span>
                <span className="text-foreground">− {formatMoney(totals.discount)}</span>
              </div>
            )}
            {Number(parseDecimal(String(totals.freight)) ?? 0) > 0 && (
              <div className="flex justify-between">
                <span className="text-muted-foreground">Frete</span>
                <span className="text-foreground">{formatMoney(parseDecimal(String(totals.freight)))}</span>
              </div>
            )}
            {Number(parseDecimal(String(totals.other)) ?? 0) > 0 && (
              <div className="flex justify-between">
                <span className="text-muted-foreground">Outros</span>
                <span className="text-foreground">{formatMoney(parseDecimal(String(totals.other)))}</span>
              </div>
            )}
            <div className="flex items-center justify-between border-t border-border pt-3 text-lg font-semibold">
              <span className="text-foreground">Total</span>
              <span className="flex items-center gap-2 text-foreground" data-testid="sale-total">
                {calculating && <LoaderCircle className="size-4 animate-spin text-muted-foreground" />}
                {formatMoney(totals.total)}
              </span>
            </div>
            {aboveLimit && <DiscountApprovalNotice limit={maxDiscount} approverName={approval.approverName} onAsk={approval.ask} />}
            {errors.general && <FormAlert message={errors.general} />}
            {!storeId && <p className="text-xs text-muted-foreground">Escolha a loja da venda.</p>}
          </CardContent>
        </Card>
      </div>

      {approval.dialog}
      <PaymentDialog
        open={paying}
        onOpenChange={setPaying}
        total={totalCents}
        hasCustomer={!!draft.customer}
        schedule={calculating ? undefined : server?.schedule}
        scheduleWeights={server?.scheduleWeights}
        pending={save.isPending}
        error={save.error ? errorMessage(save.error) : null}
        onConfirm={(payments) => save.mutate({ payments })}
      />
    </div>
  );
}
