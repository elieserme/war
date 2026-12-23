/**
 * A title typed by hand (/finance/titles/new?kind=receivable|payable, /finance/titles/:id/edit):
 * the partner, description, category, total and the installments — one due date, a payment term
 * (the API splits the total) or the installments typed. Titles of documents change with them.
 */
import { ReactNode, useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle, Plus, Save, Trash2 } from '@/components/icons';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { saveDocument } from '@/api/save-document';
import { type FinancialTitle, installmentsGap, moneyInput, type TitleKind, useCategories, useCostCenters, usePartnerName } from '@/api/finance';
import { fromCents, usePaymentTerms } from '@/api/sales';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { formatMoney, parseDecimal, today } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Textarea } from '@/components/ui/textarea';
import { FormAlert } from '@/components/erp/form-alert';
import { type CustomerChoice, CustomerPicker } from '@/components/erp/pickers';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { invalidateFinance } from './settle-dialog';
import { useDraftChanged, useUnsavedChanges } from '@/hooks/use-unsaved-changes';

type Mode = 'single' | 'term' | 'manual';
interface Row {
  key: string;
  id?: string;
  dueDate: string;
  amount: string;
}

export interface TitleDraft {
  partner: CustomerChoice | null;
  description: string;
  categoryId: string;
  costCenterId: string;
  storeId: string;
  issueDate: string;
  documentNumber: string;
  total: string;
  mode: Mode;
  dueDate: string;
  paymentTermId: string;
  firstDueDate: string;
  rows: Row[];
  notes: string;
  /** On a new title: none, or the series it starts (02, recurrence) */
  repeat: '' | 'weekly' | 'monthly' | 'yearly';
  repeatCount: string;
}

let sequence = 0;
const key = () => `r-${++sequence}`;
const NONE = '__none__';

export const emptyTitle = (storeId: string | null): TitleDraft => ({
  partner: null,
  description: '',
  categoryId: '',
  costCenterId: '',
  storeId: storeId ?? '',
  issueDate: today(),
  documentNumber: '',
  total: '',
  mode: 'single',
  dueDate: today(),
  paymentTermId: '',
  firstDueDate: today(),
  rows: [],
  notes: '',
  repeat: '',
  repeatCount: '12',
});

export function titleBody(kind: TitleKind, draft: TitleDraft) {
  const total = parseDecimal(draft.total) ?? '0';
  const installments =
    draft.mode === 'single'
      ? [{ dueDate: draft.dueDate, amount: total }]
      : draft.mode === 'manual'
        ? draft.rows.map((row) => ({ ...(row.id ? { id: row.id } : {}), dueDate: row.dueDate, amount: parseDecimal(row.amount) ?? '0' }))
        : [];
  return {
    kind,
    partnerId: draft.partner?.id ?? null,
    description: draft.description.trim(),
    categoryId: draft.categoryId || null,
    costCenterId: draft.costCenterId || null,
    storeId: draft.storeId || null,
    issueDate: draft.issueDate || null,
    documentNumber: draft.documentNumber.trim() || null,
    totalAmount: total,
    notes: draft.notes.trim() || null,
    installments,
    ...(draft.mode === 'term' ? { paymentTermId: draft.paymentTermId, firstDueDate: draft.firstDueDate } : {}),
    ...(draft.repeat ? { repeat: { frequency: draft.repeat, count: Number(draft.repeatCount) } } : {}),
  };
}

function Field({ label, htmlFor, children, className }: { label: string; htmlFor?: string; children: ReactNode; className?: string }) {
  return (
    <div className={className ?? 'space-y-2'}>
      <Label htmlFor={htmlFor}>{label}</Label>
      {children}
    </div>
  );
}

export function TitleFormPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { company } = useAuth();
  const { stores, storeId: chosenStore } = useStore();
  const queryClient = useQueryClient();
  const existing = useQuery({
    queryKey: ['financial-titles', company?.id, id],
    queryFn: ({ signal }) => api.get<FinancialTitle>(`/financial-titles/${id}`, undefined, { signal }),
    enabled: !!id,
  });
  const title = existing.data;
  const kind: TitleKind = title?.kind ?? (params.get('kind') === 'payable' ? 'payable' : 'receivable');
  const categories = useCategories(kind === 'receivable' ? 'income' : 'expense');
  const costCenters = useCostCenters();
  const terms = usePaymentTerms();
  const partnerName = usePartnerName(title?.partnerId);
  const [draft, setDraft] = useState<TitleDraft | null>(() => (id ? null : emptyTitle(chosenStore)));
  const { allowLeave } = useUnsavedChanges(useDraftChanged(draft));

  useEffect(() => {
    if (!title || draft || (title.partnerId && !partnerName)) return;
    setDraft({
      ...emptyTitle(title.storeId),
      partner: title.partnerId ? { id: title.partnerId, name: partnerName ?? '', document: null } : null,
      description: title.description,
      categoryId: title.categoryId,
      costCenterId: title.costCenterId ?? '',
      issueDate: title.issueDate,
      documentNumber: title.documentNumber ?? '',
      total: moneyInput(title.totalAmount),
      mode: 'manual',
      rows: title.installments.map((installment) => ({ key: installment.id ?? key(), id: installment.id, dueDate: installment.dueDate, amount: moneyInput(installment.amount) })),
      notes: title.notes ?? '',
      repeat: '',
      repeatCount: '12',
    });
  }, [title, draft, partnerName]);

  const save = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () => {
      const body = titleBody(kind, draft!);
      return saveDocument('/financial-titles', id, body);
    },
    onSuccess: (saved) => {
      allowLeave();
      invalidateFinance(queryClient);
      toast.success(id ? 'Título salvo.' : draft?.repeat ? `Títulos criados a partir de ${saved.code}.` : `Título ${saved.code} criado.`);
      navigate(`/finance/titles/${saved.id}`);
    },
  });

  if (id && existing.isLoading) return <Skeleton className="h-96" />;
  const fromDocument = title?.sourceType && title.sourceType !== 'manual';
  if (title && (fromDocument || title.status !== 'open')) {
    return (
      <div>
        <FormAlert message={fromDocument ? 'Este título é de um documento: altere o documento.' : 'Só títulos em aberto, sem baixas, podem ser alterados.'} />
      </div>
    );
  }
  if (!draft) return existing.error ? <div><FormAlert message={errorMessage(existing.error)} /></div> : <Skeleton className="h-96" />;

  const set = <K extends keyof TitleDraft>(name: K, value: TitleDraft[K]) => setDraft((current) => (current ? { ...current, [name]: value } : current));
  const setRow = (rowKey: string, patch: Partial<Row>) => set('rows', draft.rows.map((row) => (row.key === rowKey ? { ...row, ...patch } : row)));
  const gap = draft.mode === 'manual' ? installmentsGap(draft.total, draft.rows) : 0;
  const repeatCount = Number(draft.repeatCount);
  const repeatValid = !draft.repeat || (Number.isInteger(repeatCount) && repeatCount >= 2 && repeatCount <= 60);
  const ready =
    !!draft.description.trim() && !!draft.categoryId && (Number(parseDecimal(draft.total)) || 0) > 0 && (draft.mode !== 'term' || !!draft.paymentTermId) && (draft.mode !== 'manual' || (draft.rows.length > 0 && gap === 0)) && repeatValid && !save.isPending;

  return (
    <div>
      <PageToolbar
        title={id ? `Editar ${title?.code ?? ''}` : kind === 'receivable' ? 'Nova conta a receber' : 'Nova conta a pagar'}
        actions={
          <Button disabled={!ready} onClick={() => save.mutate()}>
            {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} {id ? 'Salvar' : 'Criar título'}
          </Button>
        }
      />
      {save.error && (
        <div className="mb-5">
          <FormAlert message={errorMessage(save.error)} />
        </div>
      )}
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_360px]">
        <Card className="min-w-0">
          <CardHeader>
            <CardTitle>Título</CardTitle>
          </CardHeader>
          <CardContent className="grid gap-4 sm:grid-cols-2">
            <Field label={kind === 'receivable' ? 'Cliente' : 'Fornecedor'} className="space-y-2 sm:col-span-2">
              <CustomerPicker role={kind === 'receivable' ? 'customer' : 'supplier'} value={draft.partner} onChange={(value) => set('partner', value)} />
            </Field>
            <Field label="Descrição" htmlFor="title-description" className="space-y-2 sm:col-span-2">
              <Input id="title-description" value={draft.description} onChange={(event) => set('description', event.target.value)} />
            </Field>
            <Field label="Categoria">
              <Select value={draft.categoryId} onValueChange={(value) => set('categoryId', value)}>
                <SelectTrigger aria-label="Categoria">
                  <SelectValue placeholder="Escolha a categoria" />
                </SelectTrigger>
                <SelectContent>
                  {(categories.data ?? []).map((category) => (
                    <SelectItem key={category.id} value={category.id} disabled={!category.parentId}>
                      {category.code ? `${category.code} ` : ''}
                      {category.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            {(costCenters.data ?? []).length > 0 && (
              <Field label="Centro de custo">
                <Select value={draft.costCenterId || NONE} onValueChange={(value) => set('costCenterId', value === NONE ? '' : value)}>
                  <SelectTrigger aria-label="Centro de custo">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value={NONE}>Nenhum</SelectItem>
                    {(costCenters.data ?? []).map((center) => (
                      <SelectItem key={center.id} value={center.id}>
                        {center.name}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Field>
            )}
            {stores.length > 1 && (
              <Field label="Loja">
                <Select value={draft.storeId || NONE} onValueChange={(value) => set('storeId', value === NONE ? '' : value)}>
                  <SelectTrigger aria-label="Loja">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value={NONE}>Empresa</SelectItem>
                    {stores.map((store) => (
                      <SelectItem key={store.id} value={store.id}>
                        {store.name}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Field>
            )}
            <Field label="Emissão" htmlFor="title-issue">
              <Input id="title-issue" type="date" value={draft.issueDate} onChange={(event) => set('issueDate', event.target.value)} />
            </Field>
            <Field label="Documento (nota, boleto…)" htmlFor="title-document">
              <Input id="title-document" value={draft.documentNumber} onChange={(event) => set('documentNumber', event.target.value)} />
            </Field>
            <Field label="Observações" htmlFor="title-notes" className="space-y-2 sm:col-span-2">
              <Textarea id="title-notes" value={draft.notes} onChange={(event) => set('notes', event.target.value)} />
            </Field>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Valor e vencimentos</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <Field label="Valor total (R$)" htmlFor="title-total">
              <Input id="title-total" inputMode="decimal" placeholder="0,00" value={draft.total} onChange={(event) => set('total', event.target.value)} />
            </Field>
            <RadioGroup value={draft.mode} onValueChange={(value) => set('mode', value as Mode)} className="gap-2.5">
              {(
                [
                  ['single', 'Uma parcela'],
                  ['term', 'Pela condição de pagamento'],
                  ['manual', 'Parcelas digitadas'],
                ] as const
              ).map(([value, label]) => (
                <div key={value} className="flex items-center gap-2">
                  <RadioGroupItem value={value} id={`mode-${value}`} />
                  <Label htmlFor={`mode-${value}`} className="font-normal">
                    {label}
                  </Label>
                </div>
              ))}
            </RadioGroup>
            {draft.mode === 'single' && (
              <Field label="Vencimento" htmlFor="title-due">
                <Input id="title-due" type="date" value={draft.dueDate} onChange={(event) => set('dueDate', event.target.value)} />
              </Field>
            )}
            {draft.mode === 'term' && (
              <>
                <Field label="Condição">
                  <Select value={draft.paymentTermId} onValueChange={(value) => set('paymentTermId', value)}>
                    <SelectTrigger aria-label="Condição de pagamento">
                      <SelectValue placeholder="Escolha a condição" />
                    </SelectTrigger>
                    <SelectContent>
                      {(terms.data ?? []).map((term) => (
                        <SelectItem key={term.id} value={term.id}>
                          {term.name}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                </Field>
                <Field label="Contar a partir de" htmlFor="title-first-due">
                  <Input id="title-first-due" type="date" value={draft.firstDueDate} onChange={(event) => set('firstDueDate', event.target.value)} />
                </Field>
              </>
            )}
            {draft.mode === 'manual' && (
              <div className="space-y-2">
                {draft.rows.map((row, index) => (
                  <div key={row.key} className="flex items-center gap-2">
                    <span className="w-6 text-xs text-muted-foreground">{index + 1}.</span>
                    <Input type="date" className="h-8" aria-label={`Vencimento ${index + 1}`} value={row.dueDate} onChange={(event) => setRow(row.key, { dueDate: event.target.value })} />
                    <Input className="h-8 w-28 text-end" inputMode="decimal" aria-label={`Valor ${index + 1}`} value={row.amount} onChange={(event) => setRow(row.key, { amount: event.target.value })} />
                    <Button variant="ghost" size="icon-sm" aria-label={`Remover parcela ${index + 1}`} onClick={() => set('rows', draft.rows.filter((each) => each.key !== row.key))}>
                      <Trash2 />
                    </Button>
                  </div>
                ))}
                <Button
                  variant="outline"
                  size="sm"
                  onClick={() => set('rows', [...draft.rows, { key: key(), dueDate: draft.rows.at(-1)?.dueDate ?? today(), amount: gap > 0 ? moneyInput(fromCents(gap)) : '' }])}
                >
                  <Plus /> Parcela
                </Button>
                {gap !== 0 && <p className="text-xs text-amber-600">{gap > 0 ? `Faltam ${formatMoney(fromCents(gap))}` : `Sobram ${formatMoney(fromCents(-gap))}`} para fechar o total.</p>}
              </div>
            )}
            {!id && (
              <div className="grid grid-cols-2 gap-3 border-t pt-4">
                <Field label="Repetir">
                  <Select value={draft.repeat || NONE} onValueChange={(value) => set('repeat', value === NONE ? '' : (value as TitleDraft['repeat']))}>
                    <SelectTrigger aria-label="Repetir">
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value={NONE}>Não repetir</SelectItem>
                      <SelectItem value="weekly">Toda semana</SelectItem>
                      <SelectItem value="monthly">Todo mês</SelectItem>
                      <SelectItem value="yearly">Todo ano</SelectItem>
                    </SelectContent>
                  </Select>
                </Field>
                {draft.repeat && (
                  <Field label="Quantos títulos" htmlFor="title-repeat-count">
                    <Input id="title-repeat-count" inputMode="numeric" value={draft.repeatCount} aria-invalid={!repeatValid} onChange={(event) => set('repeatCount', event.target.value)} />
                  </Field>
                )}
                {draft.repeat && (
                  <p className="col-span-2 text-xs text-muted-foreground">
                    Cria este título e as cópias seguintes, cada uma com as datas um período depois. Cada título é alterado, pago ou cancelado sozinho. {repeatValid ? '' : 'Informe de 2 a 60.'}
                  </p>
                )}
              </div>
            )}
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
