/**
 * The detail of an order (/sales/orders/:id, 06 §5): the header
 * with the status and the actions of each status (02 §7.2: quote, confirm, complete, cancel,
 * duplicate, print), the items, the totals, the payments and the history.
 */
import { ReactNode, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Ban, CheckCheck, ChevronDown, PackageCheck, Copy, FileText, Pencil, Printer, Send, Trash2, Wallet } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import { CHANNELS, EDITABLE, SALES_STATUS, type SalesOrder, type SalesPayment, usePaymentMethods, usePaymentTerms } from '@/api/sales';
import { useAuth } from '@/auth/auth-context';
import { formatDate, formatDateTime, formatMoney, formatQuantity, toNumber } from '@/shared/format';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { AuditTimeline, useUserNames } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { FiscalSection } from '@/pages/fiscal/fiscal-document-card';
import { NFCE_CHANNELS } from '@/api/fiscal';
import { SaleTaxes } from './sale-taxes';
import { PaymentDialog } from './payment-dialog';
import { openPrint, WhatsAppButton } from './sale-done';

const SALES_FIELDS: Record<string, string> = {
  status: 'Situação',
  customerId: 'Cliente',
  items: 'Itens',
  payments: 'Pagamentos',
  discountPercent: 'Desconto (%)',
  generalDiscountAmount: 'Desconto',
  freightAmount: 'Frete',
  otherAmount: 'Outros valores',
  paymentTermId: 'Condição de pagamento',
  sellerId: 'Vendedor',
  validUntil: 'Validade',
  deliveryDate: 'Entrega',
  notes: 'Observações',
  internalNotes: 'Observações internas',
  total: 'Total',
  cancelReason: 'Motivo do cancelamento',
};

function Line({ label, value, strong }: { label: string; value: ReactNode; strong?: boolean }) {
  return (
    <div className={`flex justify-between gap-4 py-1 text-sm ${strong ? 'border-t border-border pt-2 text-base font-semibold' : ''}`}>
      <span className={strong ? 'text-foreground' : 'text-muted-foreground'}>{label}</span>
      <span className="text-foreground">{value}</span>
    </div>
  );
}

function Info({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[140px_1fr] gap-3 py-1.5 text-sm">
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 break-words text-foreground">{children || '—'}</dd>
    </div>
  );
}

function CancelDialog({ onCancel }: { onCancel: (reason: string) => Promise<unknown> }) {
  const confirm = useConfirm();
  // The text area lives in the description of the confirm dialog; the reason is read on confirm
  const holder = useRef('');
  return (
    <Button
      type="button"
      variant="outline"
      onClick={() =>
        confirm({
          title: 'Cancelar esta venda?',
          description: (
            <span className="mt-2 block space-y-2">
              <span className="block">O estoque volta e as contas a receber são canceladas.</span>
              <Label htmlFor="cancel-reason">Motivo</Label>
              <Textarea id="cancel-reason" defaultValue="" onChange={(event) => (holder.current = event.target.value)} />
            </span>
          ),
          confirmLabel: 'Cancelar venda',
          destructive: true,
          action: () => onCancel(holder.current),
        })
      }
    >
      <Ban /> Cancelar
    </Button>
  );
}

export function SalePage() {
  const { id } = useParams();
  const navigate = useNavigate();
  const { can, company } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const users = useUserNames();
  const methods = usePaymentMethods();
  const terms = usePaymentTerms();
  const [paying, setPaying] = useState(false);
  const key = ['sales-orders', company?.id, id];

  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => api.get<SalesOrder>(`/sales-orders/${id}`, undefined, { signal }) });
  const order = query.data;

  const refresh = (next?: SalesOrder) => {
    if (next) queryClient.setQueryData(key, next);
    invalidateAfter(queryClient, 'sale');
  };
  const action = (path: string, body?: unknown) => api.post<SalesOrder>(`/sales-orders/${id}/${path}`, body).then(refresh);

  const complete = useMutation({
    mutationFn: (payments: SalesPayment[]) => api.post<SalesOrder>(`/sales-orders/${id}/complete`, { payments }),
    onSuccess: (next) => {
      refresh(next);
      setPaying(false);
      toast.success('Venda concluída.');
    },
  });
  const duplicate = useMutation({
    mutationFn: () => api.post<SalesOrder>(`/sales-orders/${id}/duplicate`),
    onSuccess: (copy) => {
      refresh();
      toast.success(`Cópia criada: ${copy.code}.`);
      navigate(`/sales/orders/${copy.id}`);
    },
    onError: (error) => toast.error(errorMessage(error)),
  });

  if (query.isLoading) return <Skeleton className="h-96" />;
  if (!order) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;

  const editable = EDITABLE.includes(order.status);
  const methodName = (methodId: string) => methods.data?.find((method) => method.id === methodId)?.name ?? 'Forma de pagamento';
  const title = order.status === 'quote' || order.status === 'expired' ? `Orçamento ${order.code}` : `Venda ${order.code}`;

  const simple = (label: string, path: string, icon: ReactNode, message: string, description?: string) => (
    <Button
      type="button"
      variant="outline"
      onClick={() =>
        confirm({ title: `${label}?`, description, confirmLabel: label, action: () => action(path).then(() => toast.success(message)) })
      }
    >
      {icon} {label}
    </Button>
  );

  return (
    <div>
      <PageToolbar
        title={
          <span className="flex items-center gap-3">
            {title} <StatusBadge status={order.status} label={SALES_STATUS[order.status]} />
          </span>
        }
        description={
          <>
            {order.customerName ?? 'Consumidor final'} · {formatDate(order.issueDate)} · {CHANNELS[order.channel]}
          </>
        }
        actions={
          <>
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button variant="outline">
                  <Printer /> Imprimir <ChevronDown />
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end">
                <DropdownMenuItem onSelect={() => openPrint(order.id!, 'receipt')}>
                  <Printer /> Cupom 80 mm
                </DropdownMenuItem>
                <DropdownMenuItem onSelect={() => openPrint(order.id!, 'a4')}>
                  <FileText /> Folha A4
                </DropdownMenuItem>
              </DropdownMenuContent>
            </DropdownMenu>
            <WhatsAppButton orderId={order.id!} />
            {can('sales.create') && (
              <Button type="button" variant="outline" onClick={() => duplicate.mutate()} disabled={duplicate.isPending}>
                <Copy /> Duplicar
              </Button>
            )}
          </>
        }
      />

      {/* Made offline at the counter, it took more stock than there was (docs/12 §4.2) */}
      {order.stockReview && (
        <Alert className="mb-5">
          <AlertTriangle />
          <AlertDescription className="flex flex-wrap items-center justify-between gap-3">
            <span>Feita sem conexão no balcão, esta venda pegou mais estoque do que havia. Confira o saldo dos itens e marque como revisada.</span>
            {can('sales.update') && simple('Marcar como revisada', 'review', <PackageCheck />, 'Venda marcada como revisada.')}
          </AlertDescription>
        </Alert>
      )}

      {/* Made offline, it arrived after its cash session was closed (docs/13 §3.3) */}
      {order.lateEntry && (
        <Alert className="mb-5">
          <AlertTriangle />
          <AlertDescription>
            Feita sem conexão, esta venda chegou depois do fechamento do caixa em que foi feita: entrou nele e a diferença do fechamento foi refeita.
            {order.cashSessionId && (
              <>
                {' '}
                <Link className="font-medium underline" to={`/finance/cash-sessions/${order.cashSessionId}`}>
                  Ver o caixa
                </Link>
              </>
            )}
          </AlertDescription>
        </Alert>
      )}

      {/* The actions of the status */}
      <div className="mb-5 flex flex-wrap gap-2">
        {editable && can('sales.update') && (
          <Button asChild variant="outline">
            <Link to={`/sales/orders/${order.id}/edit`}>
              <Pencil /> Editar
            </Link>
          </Button>
        )}
        {order.status === 'draft' && can('sales.update') && simple('Transformar em orçamento', 'quote', <Send />, 'Orçamento criado.')}
        {(order.status === 'draft' || order.status === 'quote') &&
          can('sales.update') &&
          simple('Confirmar', 'confirm', <CheckCheck />, 'Venda confirmada.', 'Os itens ficam reservados no estoque.')}
        {editable && can('sales.complete') && (
          <Button
            type="button"
            onClick={() => {
              complete.reset();
              setPaying(true);
            }}
          >
            <Wallet /> Concluir
          </Button>
        )}
        {(order.status === 'confirmed' || order.status === 'completed') && can('sales.cancel') && (
          <CancelDialog
            onCancel={(reason) =>
              action('cancel', { reason }).then(() => toast.success('Venda cancelada.'))
            }
          />
        )}
        {editable && order.status !== 'confirmed' && can('sales.delete') && (
          <Button
            type="button"
            variant="ghost"
            className="text-destructive"
            onClick={() =>
              confirm({
                title: 'Excluir esta venda?',
                confirmLabel: 'Excluir',
                destructive: true,
                action: () => api.delete(`/sales-orders/${id}`),
              }).then((done) => {
                if (!done) return;
                refresh();
                toast.success('Venda excluída.');
                navigate(order.status === 'quote' ? '/sales/quotes' : '/sales/orders');
              })
            }
          >
            <Trash2 /> Excluir
          </Button>
        )}
      </div>

      {order.status === 'cancelled' && order.cancelReason && <div className="mb-5"><FormAlert message={`Cancelada em ${formatDateTime(order.cancelledAt)}: ${order.cancelReason}`} /></div>}

      <Tabs defaultValue="items">
        <TabsList variant="line" className="mb-5">
          <TabsTrigger value="items">Itens ({order.items.length})</TabsTrigger>
          <TabsTrigger value="data">Dados</TabsTrigger>
          {can('sales.audit') && <TabsTrigger value="history">Histórico</TabsTrigger>}
        </TabsList>

        <TabsContent value="items">
          <div className="grid gap-5 lg:grid-cols-[1fr_340px]">
            <Card>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead className="w-10">#</TableHead>
                    <TableHead>Produto</TableHead>
                    <TableHead className="text-end">Qtd.</TableHead>
                    <TableHead className="text-end">Preço</TableHead>
                    <TableHead className="text-end">Desconto</TableHead>
                    <TableHead className="text-end">Total</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {order.items.map((item) => (
                    <TableRow key={item.id ?? item.line}>
                      <TableCell className="text-muted-foreground">{item.line}</TableCell>
                      <TableCell>
                        <Link to={`/registry/products/${item.productId}`} className="font-medium text-foreground hover:text-primary">
                          {item.description}
                        </Link>
                        {item.notes && <div className="text-xs text-muted-foreground">{item.notes}</div>}
                      </TableCell>
                      <TableCell className="text-end">
                        {formatQuantity(item.quantity)} {item.unitCode}
                      </TableCell>
                      <TableCell className="text-end">{formatMoney(item.unitPrice)}</TableCell>
                      <TableCell className="text-end">{toNumber(item.discountAmount) > 0 ? formatMoney(item.discountAmount) : '—'}</TableCell>
                      <TableCell className="text-end font-medium text-foreground">{formatMoney(item.total)}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </Card>
            <div className="space-y-5">
              <Card>
                <CardHeader>
                  <CardTitle>Totais</CardTitle>
                </CardHeader>
                <CardContent>
                  <Line label="Subtotal" value={formatMoney(order.subtotal)} />
                  {toNumber(order.discountAmount) > 0 && <Line label="Descontos" value={`− ${formatMoney(order.discountAmount)}`} />}
                  {toNumber(order.freightAmount) > 0 && <Line label="Frete" value={formatMoney(order.freightAmount)} />}
                  {toNumber(order.otherAmount) > 0 && <Line label="Outros" value={formatMoney(order.otherAmount)} />}
                  <Line label="Total" value={formatMoney(order.total)} strong />
                  {order.totalCost !== undefined && toNumber(order.total) > 0 && (
                    <div className="mt-2 text-xs text-muted-foreground">
                      Custo {formatMoney(order.totalCost)} · margem {(((toNumber(order.total) - toNumber(order.totalCost)) * 100) / toNumber(order.total)).toFixed(1).replace('.', ',')}%
                    </div>
                  )}
                </CardContent>
              </Card>
              {order.payments.length > 0 && (
                <Card>
                  <CardHeader>
                    <CardTitle>Pagamentos</CardTitle>
                  </CardHeader>
                  <CardContent>
                    {order.payments.map((payment) => (
                      <Line
                        key={payment.id ?? payment.paymentMethodId}
                        label={`${methodName(payment.paymentMethodId)}${payment.installments > 1 ? ` (${payment.installments}x)` : ''}`}
                        value={formatMoney(payment.amount)}
                      />
                    ))}
                    {toNumber(order.changeAmount) > 0 && <Line label="Troco" value={formatMoney(order.changeAmount)} />}
                  </CardContent>
                </Card>
              )}
              {can('fiscal.read') && (import.meta.env.VITE_FISCAL_NEXT === 'true' ? (
                <SaleTaxes
                  payments={order.payments.map((payment) => ({
                    id: payment.id,
                    kind: methods.data?.find((method) => method.id === payment.paymentMethodId)?.kind,
                  }))}
                  counter={order.channel === 'counter' && !order.offlineAt && !order.serviceOrderId}
                  customerDocument={order.customerDocument}
                  customerName={order.customerName}
                  freight={toNumber(order.freightAmount) > 0}
                  other={toNumber(order.otherAmount) > 0}
                  key={order.id + order.status}
                  saleId={order.id}
                  storeId={order.storeId}
                  completed={order.status === 'completed'}
                />
              ) : (
                <>
                  <FiscalSection source="sales_order" sourceId={order.id} sourceStatus={order.status} />
                  {NFCE_CHANNELS.includes(order.channel) && (
                    <FiscalSection source="sales_order_nfce" sourceId={order.id} sourceStatus={order.status} />
                  )}
                </>
              ))}
            </div>
          </div>
        </TabsContent>

        <TabsContent value="data">
          <Card>
            <CardContent className="grid gap-x-10 lg:grid-cols-2">
              <dl>
                <Info label="Cliente">
                  {order.customerId ? (
                    <Link to={`/registry/partners/${order.customerId}`} className="hover:text-primary">
                      {order.customerName}
                    </Link>
                  ) : (
                    'Consumidor final'
                  )}
                </Info>
                <Info label="Vendedor">{order.sellerId && users.get(order.sellerId)}</Info>
                <Info label="Canal">{CHANNELS[order.channel]}</Info>
                <Info label="Condição">{order.paymentTermId && terms.data?.find((term) => term.id === order.paymentTermId)?.name}</Info>
                <Info label="Emissão">{formatDate(order.issueDate)}</Info>
                {order.validUntil && <Info label="Validade">{formatDate(order.validUntil)}</Info>}
                {order.deliveryDate && <Info label="Entrega">{formatDate(order.deliveryDate)}</Info>}
              </dl>
              <dl>
                {order.confirmedAt && <Info label="Confirmada em">{formatDateTime(order.confirmedAt)}</Info>}
                {order.completedAt && <Info label="Concluída em">{formatDateTime(order.completedAt)}</Info>}
                {order.cancelledAt && <Info label="Cancelada em">{formatDateTime(order.cancelledAt)}</Info>}
                {order.approvedDiscountBy && <Info label="Desconto aprovado por">{users.get(order.approvedDiscountBy) ?? '—'}</Info>}
                <Info label="Observações">{order.notes && <span className="whitespace-pre-line">{order.notes}</span>}</Info>
                <Info label="Obs. internas">{order.internalNotes && <span className="whitespace-pre-line">{order.internalNotes}</span>}</Info>
              </dl>
            </CardContent>
          </Card>
        </TabsContent>

        {can('sales.audit') && (
          <TabsContent value="history">
            <Card>
              <CardContent>
                <AuditTimeline resource="sales-orders" id={order.id!} labels={SALES_FIELDS} />
              </CardContent>
            </Card>
          </TabsContent>
        )}
      </Tabs>

      <PaymentDialog
        open={paying}
        onOpenChange={setPaying}
        total={Math.round(toNumber(order.total) * 100)}
        hasCustomer={!!order.customerId}
        pending={complete.isPending}
        error={complete.error ? errorMessage(complete.error) : null}
        onConfirm={(payments) => complete.mutate(payments)}
      />
    </div>
  );
}
