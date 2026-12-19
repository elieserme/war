/**
 * The form of a purchase order (/purchasing/orders/new, …/:id/edit) or of a receipt without an
 * order (/purchasing/receipts/new, …/:id/edit): the supplier, where the goods go, the lines, the
 * freight and other costs, and (receipts) the invoice and the payable. Only drafts are edited.
 */
import { ReactNode, useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { FileCode, LoaderCircle, Save } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type CostBasis, positiveMeasure, itemsToLines, linesToOrderItems, linesToReceiptItems, moneyText, type PurchaseLine, type PurchaseOrder, type PurchaseReceipt, type PurchaseReceiptItem, purchaseTotals } from '@/api/purchases';
import { fromCents, usePaymentTerms } from '@/api/sales';
import { usePartnerNames, useWarehouses } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { formatMoney, parseDecimal, today } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { FormAlert } from '@/components/erp/form-alert';
import { type CustomerChoice, CustomerPicker } from '@/components/erp/pickers';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { errorsOf, PurchaseLines } from './purchase-lines';
import { useDraftChanged, useUnsavedChanges } from '@/hooks/use-unsaved-changes';

export type PurchaseKind = 'order' | 'receipt';
export const RESOURCE: Record<PurchaseKind, string> = { order: 'purchase-orders', receipt: 'purchase-receipts' };
export const PATH: Record<PurchaseKind, string> = { order: '/purchasing/orders', receipt: '/purchasing/receipts' };

export interface PurchaseDraft {
  supplier: CustomerChoice | null;
  storeId: string;
  warehouseId: string;
  issueDate: string;
  expectedDate: string;
  paymentTermId: string;
  freight: string;
  basis?: CostBasis;
  insurance?: string;
  other: string;
  notes: string;
  internalNotes: string;
  invoiceNumber: string;
  invoiceSeries: string;
  invoiceDate: string;
  invoiceKey: string;
  generatePayable: boolean;
  lines: PurchaseLine[];
}

const NONE = '__none__';
export const emptyPurchase = (storeId: string | null): PurchaseDraft => ({
  supplier: null,
  storeId: storeId ?? '',
  warehouseId: '',
  issueDate: today(),
  expectedDate: '',
  paymentTermId: '',
  freight: '',
  other: '',
  notes: '',
  internalNotes: '',
  invoiceNumber: '',
  invoiceSeries: '',
  invoiceDate: '',
  invoiceKey: '',
  generatePayable: true,
  lines: [],
});

const text = (value: string) => value.trim() || null;

export function purchaseBody(kind: PurchaseKind, draft: PurchaseDraft) {
  const common = {
    supplierId: draft.supplier?.id ?? null,
    warehouseId: draft.warehouseId || null,
    paymentTermId: draft.paymentTermId || null,
    freightAmount: parseDecimal(draft.freight) ?? '0',
    otherCosts: parseDecimal(draft.other) ?? '0',
    notes: text(draft.notes),
  };
  if (kind === 'order') {
    return {
      ...common,
      storeId: draft.storeId || null,
      issueDate: draft.issueDate || null,
      expectedDate: draft.expectedDate || null,
      internalNotes: text(draft.internalNotes),
      items: linesToOrderItems(draft.lines),
    };
  }
  return {
    ...common,
    invoiceNumber: text(draft.invoiceNumber),
    invoiceSeries: text(draft.invoiceSeries),
    invoiceDate: draft.invoiceDate || null,
    invoiceKey: draft.invoiceKey.replace(/\D/g, '') || null,
    generatePayable: draft.generatePayable,
    ...(draft.insurance ? { insuranceAmount: parseDecimal(draft.insurance) } : {}),
    items: linesToReceiptItems(draft.lines, draft.basis),
  };
}

function Field({ label, htmlFor, children }: { label: string; htmlFor?: string; children: ReactNode }) {
  return (
    <div className="space-y-2">
      <Label htmlFor={htmlFor}>{label}</Label>
      {children}
    </div>
  );
}

export function PurchaseFormPage({ kind }: { kind: PurchaseKind }) {
  const { id } = useParams();
  const navigate = useNavigate();
  const { company } = useAuth();
  const { stores, storeId: chosenStore } = useStore();
  const queryClient = useQueryClient();
  const terms = usePaymentTerms();
  const warehouses = useWarehouses();
  const existing = useQuery({
    queryKey: [RESOURCE[kind], company?.id, id],
    queryFn: ({ signal }) => api.get<PurchaseOrder & PurchaseReceipt>(`/${RESOURCE[kind]}/${id}`, undefined, { signal }),
    enabled: !!id,
  });
  const document = existing.data;
  const supplierNames = usePartnerNames([document?.supplierId]);
  const [draft, setDraft] = useState<PurchaseDraft | null>(() => (id ? null : emptyPurchase(chosenStore ?? (stores.length === 1 ? stores[0].id : null))));
  const { allowLeave } = useUnsavedChanges(useDraftChanged(draft));

  useEffect(() => {
    if (!document || draft || !supplierNames.size) return;
    setDraft({
      ...emptyPurchase(document.storeId ?? null),
      supplier: { id: document.supplierId, name: supplierNames.get(document.supplierId) ?? '', document: null },
      warehouseId: document.warehouseId ?? '',
      issueDate: document.issueDate ?? '',
      expectedDate: document.expectedDate ?? '',
      paymentTermId: document.paymentTermId ?? '',
      freight: moneyText(document.freightAmount),
      basis: document.items.some((item) => (item as PurchaseReceiptItem).weightKg) ? 'weightKg'
        : document.items.some((item) => (item as PurchaseReceiptItem).volumeLiters) ? 'volumeLiters' : 'value',
      insurance: moneyText(document.insuranceAmount),
      other: moneyText(document.otherCosts),
      notes: document.notes ?? '',
      internalNotes: document.internalNotes ?? '',
      invoiceNumber: document.invoiceNumber ?? '',
      invoiceSeries: document.invoiceSeries ?? '',
      invoiceDate: document.invoiceDate ?? '',
      invoiceKey: document.invoiceKey ?? '',
      generatePayable: document.generatePayable ?? true,
      lines: itemsToLines(document.items),
    });
  }, [document, draft, supplierNames]);

  // A new order follows the store of the switcher until one is chosen
  useEffect(() => {
    if (!id && draft && !draft.storeId && chosenStore) setDraft({ ...draft, storeId: chosenStore });
  }, [id, draft, chosenStore]);

  const capabilities = useQuery({
    queryKey: ['purchase-cost-measures'],
    enabled: kind === 'receipt' && !id,
    retry: false,
    queryFn: () => api.get<{ enabled: boolean }>('/purchase-receipts/cost-measures'),
  });
  const save = useMutation({
    mutationFn: () => {
      const body = purchaseBody(kind, draft!);
      return id ? api.put<{ id: string; code: string }>(`/${RESOURCE[kind]}/${id}`, body) : api.post<{ id: string; code: string }>(`/${RESOURCE[kind]}`, body);
    },
    onSuccess: (saved) => {
      allowLeave();
      queryClient.invalidateQueries({ queryKey: [RESOURCE[kind]] });
      toast.success(id ? 'Salvo.' : `${kind === 'order' ? 'Pedido' : 'Recebimento'} ${saved.code} criado.`);
      navigate(`${PATH[kind]}/${saved.id}`);
    },
  });
  const errors = errorsOf(save.error);

  if (id && existing.isLoading) return <Skeleton className="h-96" />;
  if (id && document && document.status !== 'draft') {
    return (
      <div>
        <FormAlert message="Só rascunhos podem ser alterados." />
      </div>
    );
  }
  if (!draft) {
    return existing.error ? (
      <div>
        <FormAlert message={errorMessage(existing.error)} />
      </div>
    ) : (
      <Skeleton className="h-96" />
    );
  }

  const set = <K extends keyof PurchaseDraft>(key: K, value: PurchaseDraft[K]) => setDraft((current) => (current ? { ...current, [key]: value } : current));
  const totals = purchaseTotals(draft.lines, draft.freight, draft.other);
  const insuranceCents = Math.round(Number(parseDecimal(draft.insurance ?? '')) * 100);
  totals.total += insuranceCents;
  const storeWarehouses = (warehouses.data ?? []).filter((warehouse) => kind === 'receipt' || !draft.storeId || warehouse.storeId === draft.storeId);
  const basis = draft.basis ?? 'value';
  const measuresValid = basis === 'value' || draft.lines.every((line) => positiveMeasure(line.measure));
  const ready = measuresValid && !!draft.supplier && draft.lines.length > 0 && (kind === 'order' ? !!draft.storeId : !!draft.warehouseId) && !save.isPending;

  return (
    <div>
      <PageToolbar
        title={id ? `Editar ${document?.code ?? ''}` : kind === 'order' ? 'Novo pedido de compra' : 'Novo recebimento'}
        actions={
          <>
            {kind === 'receipt' && !id && (
              <Button asChild variant="outline">
                <Link to={`${PATH.receipt}/import`}>
                  <FileCode /> Importar da NF-e
                </Link>
              </Button>
            )}
            <Button type="button" disabled={!ready} onClick={() => save.mutate()}>
              {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} {id ? 'Salvar' : kind === 'order' ? 'Criar pedido' : 'Criar recebimento'}
            </Button>
          </>
        }
      />
      {errors.general && (
        <div className="mb-5">
          <FormAlert message={errors.general} />
        </div>
      )}
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_340px]">
        <div className="min-w-0 space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Fornecedor</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4 sm:grid-cols-2">
              <div className="sm:col-span-2">
                <CustomerPicker role="supplier" value={draft.supplier} onChange={(value) => set('supplier', value)} />
              </div>
              {kind === 'order' && stores.length > 1 && (
                <Field label="Loja">
                  <Select value={draft.storeId} onValueChange={(value) => setDraft({ ...draft, storeId: value, warehouseId: '' })}>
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
              <Field label="Depósito">
                <Select value={draft.warehouseId || NONE} onValueChange={(value) => set('warehouseId', value === NONE ? '' : value)}>
                  <SelectTrigger aria-label="Depósito">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value={NONE}>{kind === 'order' ? 'Padrão da loja' : 'Escolha o depósito'}</SelectItem>
                    {storeWarehouses.map((warehouse) => (
                      <SelectItem key={warehouse.id} value={warehouse.id}>
                        {warehouse.name} ({warehouse.code})
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Field>
            </CardContent>
          </Card>

          {kind === 'receipt' && (
            <Card>
              <CardHeader>
                <CardTitle>Nota fiscal</CardTitle>
              </CardHeader>
              <CardContent className="grid gap-4 sm:grid-cols-3">
                <Field label="Número" htmlFor="invoice-number">
                  <Input id="invoice-number" value={draft.invoiceNumber} onChange={(event) => set('invoiceNumber', event.target.value)} />
                </Field>
                <Field label="Série" htmlFor="invoice-series">
                  <Input id="invoice-series" value={draft.invoiceSeries} onChange={(event) => set('invoiceSeries', event.target.value)} />
                </Field>
                <Field label="Emissão" htmlFor="invoice-date">
                  <Input id="invoice-date" type="date" value={draft.invoiceDate} onChange={(event) => set('invoiceDate', event.target.value)} />
                </Field>
                <div className="sm:col-span-3">
                  <Field label="Chave de acesso (44 dígitos)" htmlFor="invoice-key">
                    <Input id="invoice-key" inputMode="numeric" value={draft.invoiceKey} onChange={(event) => set('invoiceKey', event.target.value)} />
                  </Field>
                </div>
              </CardContent>
            </Card>
          )}

          {kind === 'receipt' && (id ? document?.supportsCostMeasures : capabilities.data?.enabled) && (
            <fieldset className="mb-4 space-y-3 rounded-lg border p-4">
              <legend className="px-1 font-medium">Rateio de custos</legend>
              <Select value={basis} onValueChange={(value) => setDraft({ ...draft, basis: value as CostBasis,
                lines: draft.lines.map((line) => ({ ...line, measure: '' })) })}>
                <SelectTrigger aria-label="Critério de rateio"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem value="value">Valor líquido</SelectItem>
                  <SelectItem value="weightKg">Peso (kg)</SelectItem>
                  <SelectItem value="volumeLiters">Volume (L)</SelectItem>
                </SelectContent>
              </Select>
              {basis !== 'value' && <>
                <p className="text-sm">Informe o total de cada linha, com até quatro casas decimais. Trocar o critério limpa as medidas.</p>
                {draft.lines.map((line, index) => (
                  <label key={line.key} className="grid grid-cols-[1fr_8rem] items-center gap-2">
                    <span>{index + 1}. {line.name} ({basis === 'weightKg' ? 'kg' : 'L'})</span>
                    <Input inputMode="decimal" value={line.measure ?? ''} aria-invalid={!positiveMeasure(line.measure)}
                      onChange={(event) => set('lines', draft.lines.map((entry) => entry.key === line.key
                        ? { ...entry, measure: event.target.value } : entry))} />
                  </label>
                ))}
                {!measuresValid && <FormAlert message="Preencha todas as medidas com valores positivos até 99.999.999." />}
              </>}
            </fieldset>
          )}
          <PurchaseLines lines={draft.lines} onChange={(lines) => set('lines', lines)} errors={errors.items} receipt={kind === 'receipt'} warehouseId={draft.warehouseId} />

          <Card>
            <CardHeader>
              <CardTitle>Observações</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4 sm:grid-cols-2">
              <Field label={kind === 'order' ? 'Ao fornecedor' : 'Observações'} htmlFor="notes">
                <Textarea id="notes" value={draft.notes} onChange={(event) => set('notes', event.target.value)} />
              </Field>
              {kind === 'order' && (
                <Field label="Internas" htmlFor="internal-notes">
                  <Textarea id="internal-notes" value={draft.internalNotes} onChange={(event) => set('internalNotes', event.target.value)} />
                </Field>
              )}
            </CardContent>
          </Card>
        </div>

        <Card className="lg:sticky lg:top-5">
          <CardHeader>
            <CardTitle>Valores</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            {kind === 'order' && (
              <div className="grid grid-cols-2 gap-3">
                <Field label="Emissão" htmlFor="issue-date">
                  <Input id="issue-date" type="date" value={draft.issueDate} onChange={(event) => set('issueDate', event.target.value)} />
                </Field>
                <Field label="Previsão" htmlFor="expected-date">
                  <Input id="expected-date" type="date" value={draft.expectedDate} onChange={(event) => set('expectedDate', event.target.value)} />
                </Field>
              </div>
            )}
            <Field label="Condição de pagamento">
              <Select value={draft.paymentTermId || NONE} onValueChange={(value) => set('paymentTermId', value === NONE ? '' : value)}>
                <SelectTrigger aria-label="Condição de pagamento">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={NONE}>À vista</SelectItem>
                  {(terms.data ?? []).map((term) => (
                    <SelectItem key={term.id} value={term.id}>
                      {term.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            {kind === 'receipt' && (
              <div className="flex items-center justify-between gap-3">
                <Label htmlFor="generate-payable">Gerar conta a pagar</Label>
                <Switch id="generate-payable" checked={draft.generatePayable} onCheckedChange={(value) => set('generatePayable', value)} />
              </div>
            )}
            <div className="grid grid-cols-2 gap-3">
              <Field label="Frete (R$)" htmlFor="freight">
                <Input id="freight" inputMode="decimal" placeholder="0,00" value={draft.freight} onChange={(event) => set('freight', event.target.value)} />
              </Field>
              <Field label="Outros custos (R$)" htmlFor="other">
                <Input id="other" inputMode="decimal" placeholder="0,00" value={draft.other} onChange={(event) => set('other', event.target.value)} />
              </Field>
            </div>
            <div className="space-y-1.5 border-t border-border pt-4 text-sm">
              <div className="flex justify-between">
                <span className="text-muted-foreground">Produtos</span>
                <span className="text-foreground">{formatMoney(fromCents(totals.subtotal))}</span>
              </div>
              {totals.discount > 0 && (
                <div className="flex justify-between">
                  <span className="text-muted-foreground">Descontos</span>
                  <span className="text-foreground">− {formatMoney(fromCents(totals.discount))}</span>
                </div>
              )}
              <div className="flex justify-between pt-1 text-base font-semibold">
                <span className="text-foreground">Total</span>
                <span className="text-foreground" data-testid="purchase-total">
                  {formatMoney(fromCents(totals.total))}
                </span>
              </div>
              {insuranceCents > 0 && <p>Seguro incluído no total: {formatMoney(fromCents(insuranceCents))}</p>}
              {kind === 'receipt' && <p className="text-xs text-muted-foreground">O frete e os outros custos são rateados no custo dos itens.</p>}
            </div>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
