/**
 * Nova OS and the edit of an order (/service-orders/new, /service-orders/:id/edit; 06 §5): the
 * customer and the contact, the equipments left, the issue, the questionnaire of the company
 * (the required questions answered to open it), the photos of the entry (sent once the order
 * exists), the parts and services, the deadline, the technician and the values. A new order
 * opens its print in a new tab (the entry, the questionnaire answered and the contract of
 * provision of services, 04 §8.1) for the customer to sign.
 */
import { ReactNode, useEffect, useMemo, useState } from 'react';
import { LotsField } from '@/components/erp/lots-field';
import { defaultWarehouseOf, useWarehouses } from '@/api/stock';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle, Plus, Save, Trash2 } from '@/components/icons';
import { useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import { answersBody, EDITABLE, LOCATIONS, missingAnswers, PRIORITIES, type ServiceOrder, useServiceOrderQuestions } from '@/api/service-orders';
import { fromCents, usePaymentTerms } from '@/api/sales';
import { useLoadedCompanySettings } from '@/api/company-settings';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { formatMoney } from '@/shared/format';
import { maskPhone } from '@/shared/masks';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle, CardAction } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { useUserNames } from '@/components/erp/audit-timeline';
import { FormAlert } from '@/components/erp/form-alert';
import { CustomerPicker, ProductSearch } from '@/components/erp/pickers';
import { PageToolbar } from '@/layouts/app/components/page-header';
import type { PartnerRow } from '@/pages/registry/partners/partners-page';
import { addItem, draftToBody, emptyEquipment, emptyServiceOrder, type EquipmentDraft, orderToDraft, orderTotals, type ServiceOrderDraft } from './service-order-model';
import { useDraftChanged, useUnsavedChanges } from '@/hooks/use-unsaved-changes';
import { type PendingPhoto, PhotosCard, QuestionnaireCard, uploadPhotos } from './service-order-extras';

const NONE = '__none__';

function Field({ label, htmlFor, error, className, children }: { label: string; htmlFor?: string; error?: string; className?: string; children: ReactNode }) {
  return (
    <div className={`space-y-2 ${className ?? ''}`}>
      <Label htmlFor={htmlFor}>{label}</Label>
      {children}
      {error && <p className="text-sm text-destructive">{error}</p>}
    </div>
  );
}

const EQUIPMENT_FIELDS: { name: keyof EquipmentDraft; label: string; wide?: boolean }[] = [
  { name: 'equipmentType', label: 'Tipo (celular, notebook…)' },
  { name: 'brand', label: 'Marca' },
  { name: 'model', label: 'Modelo' },
  { name: 'serialNumber', label: 'Número de série' },
  { name: 'imei', label: 'IMEI' },
  { name: 'passwordHint', label: 'Senha / padrão de desbloqueio' },
  { name: 'accessories', label: 'Acessórios deixados', wide: true },
  { name: 'condition', label: 'Estado de conservação', wide: true },
];

export function ServiceOrderFormPage() {
  const { id } = useParams();
  const navigate = useNavigate();
  const { can, company } = useAuth();
  const { stores, storeId: chosenStore } = useStore();
  const queryClient = useQueryClient();
  const users = useUserNames();
  const terms = usePaymentTerms();
  const questions = useServiceOrderQuestions();
  const [photos, setPhotos] = useState<PendingPhoto[]>([]);
  const [tried, setTried] = useState(false);
  const [uploading, setUploading] = useState<{ sent: number; total: number } | null>(null);

  const existing = useQuery({
    queryKey: ['service-orders', company?.id, id],
    queryFn: ({ signal }) => api.get<ServiceOrder>(`/service-orders/${id}`, undefined, { signal }),
    enabled: !!id,
  });
  const customer = useQuery({
    queryKey: ['partners', company?.id, existing.data?.customerId],
    queryFn: ({ signal }) => api.get<PartnerRow>(`/partners/${existing.data!.customerId}`, undefined, { signal }),
    enabled: !!existing.data?.customerId,
  });
  // A new order waits for the company settings (its default warranty)
  const settings = useLoadedCompanySettings();
  const [draft, setDraft] = useState<ServiceOrderDraft | null>(() => (id || !settings ? null : emptyServiceOrder(settings.defaultWarrantyDays)));
  const { allowLeave } = useUnsavedChanges(useDraftChanged(draft));
  const [storeId, setStoreId] = useState<string | null>(chosenStore ?? (stores.length === 1 ? stores[0].id : null));
  const warehouses = useWarehouses();

  useEffect(() => {
    if (existing.data && customer.data && !draft) {
      setDraft({ ...orderToDraft(existing.data, customer.data.name), customer: { id: customer.data.id, name: customer.data.name, document: customer.data.document ?? null, personType: customer.data.personType } });
      setStoreId(existing.data.storeId);
    }
  }, [existing.data, customer.data, draft]);
  useEffect(() => {
    if (!id && !draft && settings) setDraft(emptyServiceOrder(settings.defaultWarrantyDays));
  }, [id, draft, settings]);
  useEffect(() => {
    if (!id && !storeId && chosenStore) setStoreId(chosenStore);
  }, [id, storeId, chosenStore]);

  const save = useMutation({
    // tab: the tab of the print of a new order, opened on the click (a tab opened after the
    // answer would be blocked as a pop-up), pointed at the print once the order exists
    mutationFn: async (tab: Window | null) => {
      // Without the questionnaire (not loaded, or not readable) a PUT keeps the answers
      const answers = questions.data ? answersBody(questions.data, draft!.answers, existing.data?.answers) : undefined;
      const body = draftToBody(draft!, storeId!, answers);
      const order = id ? await api.put<ServiceOrder>(`/service-orders/${id}`, body).then(() => existing.data!) : await api.post<ServiceOrder>('/service-orders', body);
      if (tab) tab.location.href = `/print/service-orders/${order.id}`;
      // The order is open: the photos go up now, a failure does not undo it
      let failed: string[] = [];
      if (!id && photos.length) {
        setUploading({ sent: 0, total: photos.length });
        failed = await uploadPhotos(order.id, photos, (sent) => setUploading({ sent, total: photos.length }));
        setUploading(null);
      }
      return { order, failed };
    },
    onError: (_, tab) => tab?.close(),
    onSuccess: ({ order, failed }, tab) => {
      allowLeave();
      queryClient.invalidateQueries({ queryKey: ['service-orders'] });
      if (!id && !tab) {
        // The browser blocked the tab of the print: it opens from here
        toast.success(`OS ${order.code} aberta. Imprima o contrato para o cliente assinar.`, {
          duration: 15000,
          action: { label: 'Imprimir', onClick: () => window.open(`/print/service-orders/${order.id}`, '_blank', 'noopener') },
        });
      } else {
        toast.success(id ? 'OS salva.' : `OS ${order.code} aberta.`);
      }
      if (failed.length) toast.error(`Fotos não enviadas (anexe de novo na OS): ${failed.join('; ')}`, { duration: 10000 });
      navigate(`/service-orders/${order.id}`);
    },
  });
  const asked = useMemo(() => questions.data ?? [], [questions.data]);

  if (id && (existing.isLoading || customer.isLoading)) return <Skeleton className="h-96" />;
  if (existing.data && !EDITABLE.includes(existing.data.status)) {
    return (
      <div>
        <FormAlert message="Esta OS não pode mais ser alterada." />
      </div>
    );
  }
  if (!draft) return existing.error ? <div><FormAlert message={errorMessage(existing.error)} /></div> : null;

  const fieldErrors = save.error instanceof ApiError ? save.error.fieldErrors : {};
  const error = (name: string) => fieldErrors[name]?.[0];
  const answerError = Object.entries(fieldErrors).find(([name]) => name.startsWith('answers'))?.[1]?.[0];
  const others = Object.entries(fieldErrors).filter(([name]) => !['customerId', 'reportedIssue'].includes(name) && !name.startsWith('answers'));
  const general = save.error && !Object.keys(fieldErrors).length ? errorMessage(save.error) : others[0]?.[1]?.[0] ?? null;
  // The required questions are asked when the order is opened (the API checks them too)
  const missing = new Set(!id ? missingAnswers(asked, draft.answers).map((question) => question.id) : []);
  const submit = () => {
    setTried(true);
    if (missing.size) {
      toast.error('Responda as perguntas obrigatórias do questionário.');
      return;
    }
    let tab: Window | null = null;
    if (!id) {
      tab = window.open('', '_blank');
      if (tab) {
        tab.opener = null;
        tab.document.title = 'Imprimindo a OS…';
      }
    }
    save.mutate(tab);
  };
  const set = <K extends keyof ServiceOrderDraft>(name: K, value: ServiceOrderDraft[K]) => setDraft((current) => (current ? { ...current, [name]: value } : current));
  const setEquipment = (key: string, patch: Partial<EquipmentDraft>) => set('equipments', draft.equipments.map((item) => (item.key === key ? { ...item, ...patch } : item)));
  const setItem = (key: string, patch: Partial<ServiceOrderDraft['items'][number]>) => set('items', draft.items.map((item) => (item.key === key ? { ...item, ...patch } : item)));
  const totals = orderTotals(draft);
  const ready = !!storeId && !!draft.customer && !!draft.reportedIssue.trim() && !save.isPending && !questions.isLoading;

  return (
    <div>
      <PageToolbar
        title={id ? `Editar ${existing.data?.code ?? ''}` : 'Nova OS'}
        actions={
          <Button type="button" disabled={!ready} onClick={submit}>
            {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />}{' '}
            {uploading ? `Enviando fotos ${uploading.sent}/${uploading.total}` : id ? 'Salvar' : 'Abrir OS'}
          </Button>
        }
      />
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_320px]">
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Cliente</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4 md:grid-cols-2">
              <Field label="Cliente" error={error('customerId')}>
                <CustomerPicker
                  value={draft.customer}
                  onChange={(value) => setDraft((current) => (current ? { ...current, customer: value, contactName: current.contactName || value?.name || '' } : current))}
                />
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
              <Field label="Contato" htmlFor="contact-name">
                <Input id="contact-name" value={draft.contactName} onChange={(event) => set('contactName', event.target.value)} />
              </Field>
              <Field label="Telefone do contato" htmlFor="contact-phone">
                <Input id="contact-phone" inputMode="tel" value={draft.contactPhone} onChange={(event) => set('contactPhone', maskPhone(event.target.value))} />
              </Field>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>Equipamentos</CardTitle>
              <CardAction>
                <Button type="button" variant="outline" size="sm" onClick={() => set('equipments', [...draft.equipments, emptyEquipment()])}>
                  <Plus /> Equipamento
                </Button>
              </CardAction>
            </CardHeader>
            <CardContent className="space-y-5">
              {draft.equipments.map((equipment, index) => (
                <div key={equipment.key} className="rounded-lg border border-border p-4" aria-label={`Equipamento ${index + 1}`} role="group">
                  <div className="mb-3 flex items-center justify-between">
                    <span className="text-sm font-medium text-foreground">Equipamento {index + 1}</span>
                    {draft.equipments.length > 1 && (
                      <Button type="button" variant="ghost" size="icon-sm" onClick={() => set('equipments', draft.equipments.filter((item) => item.key !== equipment.key))} aria-label="Remover o equipamento">
                        <Trash2 />
                      </Button>
                    )}
                  </div>
                  <div className="grid gap-3 md:grid-cols-3">
                    {EQUIPMENT_FIELDS.map((field) => (
                      <Field key={field.name} label={field.label} htmlFor={`${equipment.key}-${field.name}`} className={field.wide ? 'md:col-span-3' : ''}>
                        <Input id={`${equipment.key}-${field.name}`} value={String(equipment[field.name] ?? '')} onChange={(event) => setEquipment(equipment.key, { [field.name]: event.target.value })} />
                      </Field>
                    ))}
                  </div>
                </div>
              ))}
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>Problema</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4 md:grid-cols-2">
              <Field label="Problema relatado" htmlFor="reported-issue" error={error('reportedIssue')} className="md:col-span-2">
                <Textarea id="reported-issue" rows={3} value={draft.reportedIssue} onChange={(event) => set('reportedIssue', event.target.value)} />
              </Field>
              {id && (
                <Field label="Diagnóstico" htmlFor="diagnosis" className="md:col-span-2">
                  <Textarea id="diagnosis" rows={3} value={draft.diagnosis} onChange={(event) => set('diagnosis', event.target.value)} />
                </Field>
              )}
              <Field label="Observações ao cliente (saem na impressão)" htmlFor="customer-notes">
                <Textarea id="customer-notes" rows={2} value={draft.customerNotes} onChange={(event) => set('customerNotes', event.target.value)} />
              </Field>
              <Field label="Observações internas" htmlFor="internal-notes">
                <Textarea id="internal-notes" rows={2} value={draft.internalNotes} onChange={(event) => set('internalNotes', event.target.value)} />
              </Field>
            </CardContent>
          </Card>

          <QuestionnaireCard
            questions={asked}
            answers={draft.answers}
            onChange={(questionId, answer) => setDraft((current) => (current ? { ...current, answers: { ...current.answers, [questionId]: answer } } : current))}
            missing={tried ? missing : new Set()}
            error={answerError}
          />
          {questions.error && <FormAlert message={`O questionário não carregou: ${errorMessage(questions.error)}`} />}

          {!id && <PhotosCard photos={photos} onChange={setPhotos} />}

          <Card>
            <CardHeader>
              <CardTitle>Peças e serviços</CardTitle>
            </CardHeader>
            <CardContent className="space-y-4">
              <ProductSearch placeholder="Buscar peça ou serviço" onPick={(product) => set('items', addItem(draft.items, product))} />
              {draft.items.length === 0 ? (
                <p className="py-4 text-center text-sm text-muted-foreground">Nenhuma peça ou serviço ainda. Podem ser incluídos depois do diagnóstico.</p>
              ) : (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Item</TableHead>
                      <TableHead className="w-20 text-end">Qtd.</TableHead>
                      <TableHead className="w-28 text-end">Preço</TableHead>
                      <TableHead className="w-24 text-end">Desc. R$</TableHead>
                      <TableHead className="w-28 text-end">Total</TableHead>
                      <TableHead className="w-10" />
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {draft.items.map((item, index) => (
                      <TableRow key={item.key} aria-label={item.name}>
                        <TableCell>
                          <div className="font-medium text-foreground">{item.name}</div>
                          <Badge variant={item.kind === 'service' ? 'info' : 'secondary'}>
                            {item.kind === 'service' ? 'Serviço' : 'Peça'}
                          </Badge>
                          {item.kind !== 'service' && (
                            <LotsField
                              productId={item.productId}
                              productName={item.name}
                              quantity={item.quantity}
                              lots={item.lots}
                              onChange={(lots) => setItem(item.key, { lots })}
                              mode="out"
                              warehouseId={existing.data?.warehouseId ?? defaultWarehouseOf(warehouses.data, storeId)}
                            />
                          )}
                        </TableCell>
                        <TableCell>
                          <Input className="h-8 text-end" inputMode="decimal" aria-label="Quantidade" value={item.quantity} onChange={(event) => setItem(item.key, { quantity: event.target.value })} />
                        </TableCell>
                        <TableCell>
                          <Input className="h-8 text-end" inputMode="decimal" aria-label="Preço" value={item.unitPrice} onChange={(event) => setItem(item.key, { unitPrice: event.target.value })} />
                        </TableCell>
                        <TableCell>
                          <Input className="h-8 text-end" inputMode="decimal" aria-label="Desconto do item" placeholder="0" value={item.discount} onChange={(event) => setItem(item.key, { discount: event.target.value })} />
                        </TableCell>
                        <TableCell className="text-end font-medium text-foreground">{formatMoney(fromCents(totals.lines[index]))}</TableCell>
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
        </div>

        <div className="space-y-5 lg:sticky lg:top-5">
          <Card>
            <CardHeader>
              <CardTitle>Atendimento</CardTitle>
            </CardHeader>
            <CardContent className="space-y-4">
              <Field label="Prioridade">
                <Select value={draft.priority} onValueChange={(value) => set('priority', value as ServiceOrderDraft['priority'])}>
                  <SelectTrigger aria-label="Prioridade">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {PRIORITIES.map((item) => (
                      <SelectItem key={item.value} value={item.value}>
                        {item.label}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Field>
              <Field label="Local do atendimento">
                <Select value={draft.serviceLocation} onValueChange={(value) => set('serviceLocation', value as ServiceOrderDraft['serviceLocation'])}>
                  <SelectTrigger aria-label="Local do atendimento">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {LOCATIONS.map((item) => (
                      <SelectItem key={item.value} value={item.value}>
                        {item.label}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Field>
              <Field label="Prometida para" htmlFor="promised-at">
                <Input id="promised-at" type="datetime-local" value={draft.promisedAt} onChange={(event) => set('promisedAt', event.target.value)} />
              </Field>
              {!id && can('service_orders.assign') && users.size > 0 && (
                <Field label="Técnico">
                  <Select value={draft.technicianId || NONE} onValueChange={(value) => set('technicianId', value === NONE ? '' : value)}>
                    <SelectTrigger aria-label="Técnico">
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value={NONE}>Sem técnico</SelectItem>
                      {[...users.entries()].map(([userId, name]) => (
                        <SelectItem key={userId} value={userId}>
                          {name}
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
              <CardTitle>Valores</CardTitle>
            </CardHeader>
            <CardContent className="space-y-3 text-sm">
              <div className="flex justify-between">
                <span className="text-muted-foreground">Peças</span>
                <span className="text-foreground">{formatMoney(fromCents(totals.products))}</span>
              </div>
              <div className="flex justify-between">
                <span className="text-muted-foreground">Serviços</span>
                <span className="text-foreground">{formatMoney(fromCents(totals.services))}</span>
              </div>
              <div className="grid grid-cols-2 gap-3">
                <Field label="Desconto (R$)" htmlFor="os-discount">
                  <Input id="os-discount" inputMode="decimal" placeholder="0,00" value={draft.discount} onChange={(event) => set('discount', event.target.value)} />
                </Field>
                <Field label="Outros (R$)" htmlFor="os-other">
                  <Input id="os-other" inputMode="decimal" placeholder="0,00" value={draft.other} onChange={(event) => set('other', event.target.value)} />
                </Field>
              </div>
              <div className="flex items-center justify-between border-t border-border pt-3 text-lg font-semibold">
                <span className="text-foreground">Total</span>
                <span className="text-foreground" data-testid="os-total">
                  {formatMoney(totals.text)}
                </span>
              </div>
              <div className="grid grid-cols-2 gap-3">
                <Field label="Garantia (dias)" htmlFor="warranty">
                  <Input id="warranty" type="number" min={0} max={3650} value={draft.warrantyDays} onChange={(event) => set('warrantyDays', event.target.value)} />
                </Field>
                <Field label="Condição">
                  <Select value={draft.paymentTermId || NONE} onValueChange={(value) => set('paymentTermId', value === NONE ? '' : value)}>
                    <SelectTrigger aria-label="Condição de pagamento">
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value={NONE}>—</SelectItem>
                      {(terms.data ?? []).map((term) => (
                        <SelectItem key={term.id} value={term.id}>
                          {term.name}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                </Field>
              </div>
              {general && <FormAlert message={general} />}
              {!storeId && <p className="text-xs text-muted-foreground">Escolha a loja da OS.</p>}
            </CardContent>
          </Card>
        </div>
      </div>
    </div>
  );
}
