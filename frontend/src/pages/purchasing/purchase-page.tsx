/**
 * The detail of a purchase order (/purchasing/orders/:id) or receipt (/purchasing/receipts/:id),
 * with the actions of its status: an order is sent, received (a draft receipt with what is left)
 * or cancelled; a receipt is confirmed (stock in, the cost apportioned, the payable) or cancelled.
 */
import { ReactNode, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Ban, CheckCheck, PackageOpen, Pencil, Printer, Send, Trash2 } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import { positiveMeasure, ORDER_STATUS, type PurchaseOrder, type PurchaseOrderItem, type PurchaseReceipt, type PurchaseReceiptItem, RECEIPT_STATUS } from '@/api/purchases';
import { usePaymentTerms } from '@/api/sales';
import { usePartnerNames, useWarehouses, warehouseLabel } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { formatDate, formatDateTime, formatMoney, formatQuantity, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { AuditTimeline } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { PATH, type PurchaseKind, RESOURCE } from './purchase-form-page';

type Doc = Omit<PurchaseOrder, 'status' | 'items'> &
  Omit<PurchaseReceipt, keyof PurchaseOrder> & { status: string; items: (PurchaseOrderItem & Partial<PurchaseReceiptItem>)[] };

function Info({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[140px_1fr] gap-3 py-1.5 text-sm">
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 whitespace-pre-line break-words text-foreground">{children || '—'}</dd>
    </div>
  );
}

function Money({ label, value, strong }: { label: string; value: string | null | undefined; strong?: boolean }) {
  return (
    <div className={strong ? 'flex justify-between border-t border-border pt-2 text-base font-semibold' : 'flex justify-between'}>
      <span className={strong ? 'text-foreground' : 'text-muted-foreground'}>{label}</span>
      <span className="text-foreground">{formatMoney(value)}</span>
    </div>
  );
}

export function PurchasePage({ kind }: { kind: PurchaseKind }) {
  const { id } = useParams();
  const navigate = useNavigate();
  const { can, company } = useAuth();
  const { stores } = useStore();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const warehouses = useWarehouses();
  const terms = usePaymentTerms();
  const reason = useRef('');
  const key = [RESOURCE[kind], company?.id, id];
  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => api.get<Doc>(`/${RESOURCE[kind]}/${id}`, undefined, { signal }) });
  const doc = query.data;
  const suppliers = usePartnerNames([doc?.supplierId]);
  const receipts = useQuery({
    queryKey: ['purchase-receipts', company?.id, 'of-order', id],
    queryFn: ({ signal }) => api.get<PurchaseReceipt[]>('/purchase-receipts', { purchaseOrderId: id, size: 50, sort: '-number' }, { signal }),
    enabled: kind === 'order' && can('purchase_receipts.read'),
  });
  const order = useQuery({
    queryKey: ['purchase-orders', company?.id, doc?.purchaseOrderId],
    queryFn: ({ signal }) => api.get<PurchaseOrder>(`/purchase-orders/${doc!.purchaseOrderId}`, undefined, { signal }),
    enabled: kind === 'receipt' && !!doc?.purchaseOrderId && can('purchase_orders.read'),
  });

  const changed = (next: Doc, message: string) => {
    queryClient.setQueryData(key, next);
    // A receipt changes its order (received quantities, status) and an order its receipts
    invalidateAfter(queryClient, 'receipt');
    toast.success(message);
  };
  const action = useMutation({
    mutationFn: (name: 'send' | 'confirm' | 'receive') => api.post<Doc>(`/${RESOURCE[kind]}/${id}/${name}`),
    onSuccess: (next, name) => {
      if (name === 'receive') {
        queryClient.invalidateQueries({ queryKey: ['purchase-receipts'] });
        toast.success(`Recebimento ${next.code} criado: confira as quantidades e confirme.`);
        navigate(`/purchasing/receipts/${next.id}`);
        return;
      }
      changed(next, name === 'send' ? 'Pedido enviado.' : 'Recebimento confirmado: estoque atualizado.');
    },
    onError: (error) => toast.error(errorMessage(error)),
  });

  if (query.isLoading) return <Skeleton className="h-96" />;
  if (!doc) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;

  const statuses: Record<string, string> = kind === 'order' ? ORDER_STATUS : RECEIPT_STATUS;
  const perm = kind === 'order' ? 'purchase_orders' : 'purchase_receipts';
  const draft = doc.status === 'draft';
  const cancellable = kind === 'order' ? (draft || doc.status === 'sent') && can('purchase_orders.approve') : (draft || doc.status === 'confirmed') && can('purchase_receipts.confirm');
  const supplier = suppliers.get(doc.supplierId) ?? '…';
  const term = terms.data?.find((each) => each.id === doc.paymentTermId)?.name ?? 'À vista';

  const cancel = () =>
    confirm({
      title: `Cancelar ${doc.code}?`,
      description: (
        <span className="mt-2 block space-y-2">
          {kind === 'receipt' && doc.status === 'confirmed' && <span className="block">As mercadorias saem do estoque e a conta a pagar é cancelada.</span>}
          {kind === 'order' && (
            <>
              <Label htmlFor="purchase-cancel-reason">Motivo</Label>
              <Textarea id="purchase-cancel-reason" onChange={(event) => (reason.current = event.target.value)} />
            </>
          )}
        </span>
      ),
      confirmLabel: 'Cancelar',
      destructive: true,
      action: () => api.post<Doc>(`/${RESOURCE[kind]}/${id}/cancel`, kind === 'order' ? { reason: reason.current || null } : undefined).then((next) => changed(next, 'Cancelado.')),
    });
  const remove = () =>
    confirm({
      title: `Excluir ${doc.code}?`,
      description: 'O rascunho vai para a lixeira.',
      confirmLabel: 'Excluir',
      destructive: true,
      action: () =>
        api.delete(`/${RESOURCE[kind]}/${id}`).then(() => {
          queryClient.invalidateQueries({ queryKey: [RESOURCE[kind]] });
          toast.success('Excluído.');
          navigate(PATH[kind]);
        }),
    });

  return (
    <div>
      <PageToolbar
        title={
          <span className="flex flex-wrap items-center gap-3">
            {doc.code} <StatusBadge status={doc.status} label={statuses[doc.status]} />
          </span>
        }
        description={supplier}
      />

      <div className="mb-5 flex flex-wrap gap-2">
        {draft && can(`${perm}.update`) && (
          <Button asChild variant="outline">
            <Link to={`${PATH[kind]}/${doc.id}/edit`}>
              <Pencil /> Editar
            </Link>
          </Button>
        )}
        {kind === 'order' && (
          <Button variant="outline" onClick={() => window.open(`/print/purchase-orders/${doc.id}`, '_blank', 'noopener')}>
            <Printer /> Imprimir
          </Button>
        )}
        {kind === 'order' && draft && can('purchase_orders.approve') && (
          <Button disabled={action.isPending} onClick={() => action.mutate('send')}>
            <Send /> Enviar ao fornecedor
          </Button>
        )}
        {kind === 'order' && (doc.status === 'sent' || doc.status === 'partially_received') && can('purchase_receipts.create') && (
          <Button disabled={action.isPending} onClick={() => action.mutate('receive')}>
            <PackageOpen /> Receber
          </Button>
        )}
        {kind === 'receipt' && draft && can('purchase_receipts.confirm') && (
          <Button disabled={action.isPending} onClick={() => action.mutate('confirm')}>
            <CheckCheck /> Confirmar recebimento
          </Button>
        )}
        {cancellable && (
          <Button variant="ghost" className="text-destructive" onClick={cancel}>
            <Ban /> Cancelar
          </Button>
        )}
        {draft && can(`${perm}.delete`) && (
          <Button variant="ghost" className="text-destructive" onClick={remove}>
            <Trash2 /> Excluir
          </Button>
        )}
      </div>

      {kind === 'receipt' && (doc.status === 'confirmed' || doc.status === 'partially_returned')
        && !doc.invoiceNumber && !doc.invoiceKey && !doc.invoiceSeries && !doc.invoiceDate
        && !(Number(doc.freightAmount) && Number(doc.otherCosts)) && !doc.items.some(item => item.lots?.length) && can('purchase_receipts.confirm') && (
        // Discard stale input when a refresh changes the observed return balance.
        <ReturnItem key={JSON.stringify([doc.id, ...doc.items.map((item) => item.returnedQuantity)])} doc={doc} changed={changed} />
      )}
      {doc.cancelReason && (
        <div className="mb-5">
          <FormAlert message={`Cancelado em ${formatDateTime(doc.cancelledAt)}: ${doc.cancelReason}`} />
        </div>
      )}

      <Tabs defaultValue="summary">
        <TabsList variant="line" className="mb-5">
          <TabsTrigger value="summary">Resumo</TabsTrigger>
          {kind === 'order' && <TabsTrigger value="receipts">Recebimentos ({receipts.data?.length ?? 0})</TabsTrigger>}
          {can(`${perm}.audit`) && <TabsTrigger value="history">Histórico</TabsTrigger>}
        </TabsList>

        <TabsContent value="summary">
          <div className="grid items-start gap-5 lg:grid-cols-[1fr_320px]">
            <div className="min-w-0 space-y-5">
              <Card>
                <CardContent className="pt-5">
                  <dl className="grid gap-x-8 md:grid-cols-2">
                    <Info label="Fornecedor">
                      <Link to={`/registry/partners/${doc.supplierId}`} className="hover:text-primary">
                        {supplier}
                      </Link>
                    </Info>
                    {kind === 'order' && stores.length > 1 && <Info label="Loja">{stores.find((store) => store.id === doc.storeId)?.name}</Info>}
                    <Info label="Depósito">{warehouseLabel(warehouses.data, doc.warehouseId)}</Info>
                    <Info label="Pagamento">{term}</Info>
                    {kind === 'order' ? (
                      <>
                        <Info label="Emissão">{formatDate(doc.issueDate)}</Info>
                        <Info label="Previsão">{doc.expectedDate && formatDate(doc.expectedDate)}</Info>
                        {doc.sentAt && <Info label="Enviado em">{formatDateTime(doc.sentAt)}</Info>}
                        <Info label="Internas">{doc.internalNotes}</Info>
                      </>
                    ) : (
                      <>
                        <Info label="Pedido">
                          {doc.purchaseOrderId && (
                            <Link to={`/purchasing/orders/${doc.purchaseOrderId}`} className="hover:text-primary">
                              {order.data?.code ?? 'abrir'}
                            </Link>
                          )}
                        </Info>
                        <Info label="Nota fiscal">{[doc.invoiceNumber, doc.invoiceSeries && `série ${doc.invoiceSeries}`, doc.invoiceDate && formatDate(doc.invoiceDate)].filter(Boolean).join(' · ')}</Info>
                        {doc.invoiceKey && <Info label="Chave">{doc.invoiceKey}</Info>}
                        <Info label="Conta a pagar">{doc.generatePayable ? 'Gerada ao confirmar' : 'Não gera'}</Info>
                        {doc.receivedAt && <Info label="Recebido em">{formatDateTime(doc.receivedAt)}</Info>}
                      </>
                    )}
                    <Info label="Observações">{doc.notes}</Info>
                  </dl>
                </CardContent>
              </Card>
              <Card>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Produto</TableHead>
                      <TableHead className="text-end">Qtd.</TableHead>
                      {kind === 'order' && <TableHead className="text-end">Recebida</TableHead>}
                      <TableHead className="text-end">Custo</TableHead>
                      <TableHead className="text-end">Desconto</TableHead>
                      {kind === 'receipt' && <TableHead className="text-end">Rateio</TableHead>}
                      <TableHead className="text-end">Total</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {doc.items.map((item, index) => (
                      <TableRow key={item.id ?? index}>
                        <TableCell>
                          <div className="font-medium text-foreground">{item.description}</div>
                          {item.weightKg && <div>Peso total: {formatQuantity(item.weightKg)} kg</div>}
                          {item.volumeLiters && <div>Volume total: {formatQuantity(item.volumeLiters)} L</div>}
                          {Number(item.returnedQuantity) > 0 && <div>Devolvido: {formatQuantity(item.returnedQuantity)}</div>}
                          {item.updateSalePrice && <div className="text-xs text-muted-foreground">Novo preço de venda {formatMoney(item.newSalePrice)}</div>}
                        </TableCell>
                        <TableCell className="text-end">{formatQuantity(item.quantity)}</TableCell>
                        {kind === 'order' && (
                          <TableCell className={toNumber(item.receivedQuantity) >= toNumber(item.quantity) ? 'text-end text-green-600' : 'text-end'}>{formatQuantity(item.receivedQuantity)}</TableCell>
                        )}
                        <TableCell className="text-end">{formatMoney(item.unitCost)}</TableCell>
                        <TableCell className="text-end">{toNumber(item.discountAmount) > 0 ? formatMoney(item.discountAmount) : '—'}</TableCell>
                        {kind === 'receipt' && <TableCell className="text-end">{toNumber(item.apportionedCosts) > 0 ? formatMoney(item.apportionedCosts) : '—'}</TableCell>}
                        <TableCell className="text-end font-medium text-foreground">{formatMoney(item.total)}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Card>
            </div>
            <Card>
              <CardHeader>
                <CardTitle>Totais</CardTitle>
              </CardHeader>
              <CardContent className="space-y-1.5 text-sm">
                <Money label="Produtos" value={doc.subtotal} />
                {toNumber(doc.discountAmount) > 0 && <Money label="Descontos" value={`-${doc.discountAmount}`} />}
                {toNumber(doc.freightAmount) > 0 && <Money label="Frete" value={doc.freightAmount} />}
                {toNumber(doc.otherCosts) > 0 && <Money label="Outros custos" value={doc.otherCosts} />}
                <Money label="Total" value={doc.total} strong />
              </CardContent>
            </Card>
          </div>
        </TabsContent>

        {kind === 'order' && (
          <TabsContent value="receipts">
            <Card>
              {(receipts.data ?? []).length === 0 ? (
                <CardContent className="py-10 text-center text-sm text-muted-foreground">Nenhum recebimento.</CardContent>
              ) : (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Código</TableHead>
                      <TableHead>Nota</TableHead>
                      <TableHead>Recebido em</TableHead>
                      <TableHead className="text-end">Total</TableHead>
                      <TableHead>Situação</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {(receipts.data ?? []).map((receipt) => (
                      <TableRow key={receipt.id} className="cursor-pointer" onClick={() => navigate(`/purchasing/receipts/${receipt.id}`)}>
                        <TableCell className="font-medium text-foreground">{receipt.code}</TableCell>
                        <TableCell>{receipt.invoiceNumber ?? '—'}</TableCell>
                        <TableCell>{formatDateTime(receipt.receivedAt)}</TableCell>
                        <TableCell className="text-end">{formatMoney(receipt.total)}</TableCell>
                        <TableCell>
                          <StatusBadge status={receipt.status} label={RECEIPT_STATUS[receipt.status]} />
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
            </Card>
          </TabsContent>
        )}

        {can(`${perm}.audit`) && (
          <TabsContent value="history">
            <Card>
              <CardContent>
                <AuditTimeline resource={RESOURCE[kind]} id={doc.id} />
              </CardContent>
            </Card>
          </TabsContent>
        )}
      </Tabs>
    </div>
  );
}


function ReturnItem({ doc, changed }: { doc: Doc; changed: (next: Doc, message: string) => void }) {
  const [lineId, selectLine] = useState('');
  const [quantity, setQuantity] = useState('');
  const [reason, setReason] = useState('');
  const remaining = (item: Doc['items'][number]) =>
    Math.round((Number(item.quantity) - Number(item.returnedQuantity ?? 0)) * 10000) / 10000;
  const line = doc.items.find((item) => item.id === lineId);
  const amount = positiveMeasure(quantity);
  const valid = line && amount && Number(amount) <= remaining(line) && reason.trim();
  const submit = useMutation({
    mutationFn: () => api.post<Doc>(`/purchase-receipts/${doc.id}/return-item`, {
      lineId, quantity: Number(amount), expectedReturned: Number(line?.returnedQuantity ?? 0), reason: reason.trim(),
    }),
    onSuccess: (next) => {
      selectLine('');
      setReason('');
      setQuantity('');
      changed(next, 'Devolução registrada e estoque atualizado.');
    },
    onError: (error) => toast.error(errorMessage(error)),
  });
  return (
    <details className="mb-5 rounded-lg border p-4">
      <summary className="cursor-pointer font-medium">Devolver mercadoria</summary>
      <fieldset disabled={submit.isPending} className="mt-3 space-y-3">
        <select className="w-full rounded-md border bg-background p-2" aria-label="Item a devolver" value={lineId}
          onChange={(event) => { selectLine(event.target.value); setQuantity(''); }}>
          <option value="">Selecione o item</option>
          {doc.items.map((item, index) => item.id && remaining(item) > 0 && (
            <option key={item.id} value={item.id}>{index + 1}. {item.description} · saldo {formatQuantity(String(remaining(item)))}</option>
          ))}
        </select>
        <Input aria-label="Quantidade a devolver" placeholder="Quantidade na unidade da compra" inputMode="decimal"
          value={quantity} onChange={(event) => setQuantity(event.target.value)} />
        {line && quantity && (!amount || Number(amount) > remaining(line)) &&
          <FormAlert message="Informe uma quantidade positiva até o saldo, com até quatro casas decimais." />}
        <Textarea aria-label="Motivo da devolução" placeholder="Motivo da devolução" value={reason}
          onChange={(event) => setReason(event.target.value)} />
        <p className="text-sm">A confirmação retira a quantidade do estoque e mantém o pedido recebido.</p>
        {doc.generatePayable && <p className="text-sm">O valor abate as parcelas por vencimento. O excedente fica em Contas a receber como crédito com o fornecedor.</p>}
        <Button type="button" disabled={!valid || submit.isPending} onClick={() => submit.mutate()}>Confirmar devolução</Button>
      </fieldset>
    </details>
  );
}
