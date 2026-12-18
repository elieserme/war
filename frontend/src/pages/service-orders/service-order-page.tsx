/**
 * The detail of a service order (/service-orders/:id, 06 §5): the status and the next steps
 * (the same rules of the board), the equipments, the issue and the diagnosis, the parts and
 * services, the progress (status history), the signatures, the NFS-e and the audit history.
 */
import { ReactNode, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowRight, Ban, CheckCheck, MessageCircle, PackageCheck, Pencil, Printer, ThumbsUp, UserCog } from '@/components/icons';
import { Link, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import {
  APPROVAL_CHANNELS,
  EDITABLE,
  LOCATIONS,
  MOVE_LABEL,
  nextSteps,
  PRIORITY_LABEL,
  PRIORITY_TONE,
  type ServiceOrder,
  type ServiceOrderStatus,
  STATUS_LABEL,
} from '@/api/service-orders';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { formatDate, formatDateTime, formatMoney, formatPhone, formatQuantity, toNumber } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { formatServiceCode } from '@/components/erp/service-code-field';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { AuditTimeline, useUserNames } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { SafeImage } from '@/components/erp/safe-image';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { SaleTaxes } from '../sales/sale-taxes';
import { FiscalSection } from '@/pages/fiscal/fiscal-document-card';
import type { PartnerRow } from '@/pages/registry/partners/partners-page';
import { ApprovalDialog, AssignDialog, CompleteDialog, DeliverDialog } from './service-order-dialogs';
import { AnswersCard, AttachmentsCard } from './service-order-extras';

const FIELDS: Record<string, string> = {
  priority: 'Prioridade',
  customerId: 'Cliente',
  contactName: 'Contato',
  contactPhone: 'Telefone do contato',
  technicianId: 'Técnico',
  promisedAt: 'Prazo',
  reportedIssue: 'Problema',
  diagnosis: 'Diagnóstico',
  solution: 'Solução',
  equipments: 'Equipamentos',
  items: 'Peças e serviços',
  discountAmount: 'Desconto',
  otherAmount: 'Outros valores',
  warrantyDays: 'Garantia',
  status: 'Situação',
};

function Info({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[150px_1fr] gap-3 py-1.5 text-sm">
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 whitespace-pre-line break-words text-foreground">{children || '—'}</dd>
    </div>
  );
}

/** The message of the status to the contact of the order. */
export function statusMessage(order: Pick<ServiceOrder, 'code' | 'status' | 'total' | 'contactName'>): string {
  const greeting = order.contactName ? `Olá, ${order.contactName.split(' ')[0]}! ` : 'Olá! ';
  const status = STATUS_LABEL[order.status].toLowerCase();
  if (order.status === 'awaiting_approval') return `${greeting}O orçamento da OS ${order.code} ficou em ${formatMoney(order.total)}. Podemos seguir com o serviço?`;
  if (order.status === 'completed') return `${greeting}Sua OS ${order.code} está pronta para retirada. Total: ${formatMoney(order.total)}.`;
  return `${greeting}Sua OS ${order.code} está ${status}.`;
}

export function ServiceOrderPage() {
  const { id } = useParams();
  const { can, company } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const users = useUserNames();
  const reason = useRef('');
  const [dialog, setDialog] = useState<'approval' | 'complete' | 'deliver' | 'assign' | null>(null);
  const key = ['service-orders', company?.id, id];
  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => api.get<ServiceOrder>(`/service-orders/${id}`, undefined, { signal }) });
  const order = query.data;
  const customer = useQuery({
    queryKey: ['partners', company?.id, order?.customerId],
    queryFn: ({ signal }) => api.get<PartnerRow & { mobile?: string | null; whatsapp?: string | null }>(`/partners/${order!.customerId}`, undefined, { signal }),
    enabled: !!order?.customerId && can('partners.read'),
  });

  const refreshed = (next: ServiceOrder) => {
    queryClient.setQueryData(key, next);
    invalidateAfter(queryClient, 'serviceOrder');
  };
  const move = useMutation({
    mutationFn: (to: ServiceOrderStatus) => api.post<ServiceOrder>(`/service-orders/${id}/status`, { status: to }),
    onSuccess: (next) => {
      refreshed(next);
      toast.success(`OS em "${STATUS_LABEL[next.status]}".`);
    },
    onError: (error) => toast.error(errorMessage(error)),
  });

  if (query.isLoading) return <Skeleton className="h-96" />;
  if (!order) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;

  const editable = EDITABLE.includes(order.status);
  const open = order.status !== 'delivered' && order.status !== 'cancelled';
  const steps = can('service_orders.update') && (editable || order.status === 'completed') ? nextSteps(order) : [];
  const customerName = customer.data?.name ?? order.contactName ?? '—';
  const phone = order.contactPhone || customer.data?.whatsapp || customer.data?.mobile || customer.data?.phone || '';
  const whatsapp = `https://wa.me/${phone.replace(/\D/g, '').length >= 10 ? `55${phone.replace(/\D/g, '')}` : ''}?text=${encodeURIComponent(statusMessage(order))}`;

  const cancel = () =>
    confirm({
      title: `Cancelar a ${order.code}?`,
      description: (
        <span className="mt-2 block space-y-2">
          <span className="block">As peças reservadas voltam ao estoque.</span>
          <Label htmlFor="os-cancel-reason">Motivo</Label>
          <Textarea id="os-cancel-reason" onChange={(event) => (reason.current = event.target.value)} />
        </span>
      ),
      confirmLabel: 'Cancelar OS',
      destructive: true,
      action: () =>
        api.post<ServiceOrder>(`/service-orders/${id}/cancel`, { reason: reason.current }).then((next) => {
          refreshed(next);
          toast.success('OS cancelada.');
        }),
    });

  return (
    <div>
      <PageToolbar
        title={
          <span className="flex flex-wrap items-center gap-3">
            {order.code} <StatusBadge status={order.status} label={STATUS_LABEL[order.status]} />
            <span className={cn('rounded px-1.5 py-0.5 text-xs font-medium', PRIORITY_TONE[order.priority])}>{PRIORITY_LABEL[order.priority]}</span>
          </span>
        }
        description={`${customerName} · aberta em ${formatDateTime(order.openedAt)}`}
        actions={
          <>
            <Button variant="outline" onClick={() => window.open(`/print/service-orders/${order.id}`, '_blank', 'noopener')}>
              <Printer /> Imprimir
            </Button>
            <Button asChild variant="outline">
              <a href={whatsapp} target="_blank" rel="noreferrer">
                <MessageCircle /> WhatsApp
              </a>
            </Button>
          </>
        }
      />

      <div className="mb-5 flex flex-wrap gap-2">
        {editable && can('service_orders.update') && (
          <Button asChild variant="outline">
            <Link to={`/service-orders/${order.id}/edit`}>
              <Pencil /> Editar
            </Link>
          </Button>
        )}
        {steps.map((step) => {
          if (step.kind === 'approval')
            return (
              <Button key="approval" onClick={() => setDialog('approval')}>
                <ThumbsUp /> Registrar resposta
              </Button>
            );
          if (step.kind === 'complete')
            return (
              can('service_orders.complete') && (
                <Button key="complete" onClick={() => setDialog('complete')}>
                  <CheckCheck /> Concluir
                </Button>
              )
            );
          if (step.kind !== 'status') return null;
          const reopen = order.status === 'completed';
          if (reopen && !can('service_orders.complete')) return null;
          return (
            <Button key={step.to} variant="outline" disabled={move.isPending} onClick={() => move.mutate(step.to)}>
              <ArrowRight /> {reopen ? 'Reabrir' : MOVE_LABEL[step.to]}
            </Button>
          );
        })}
        {order.status === 'completed' && can('service_orders.complete') && (
          <Button onClick={() => setDialog('deliver')}>
            <PackageCheck /> Entregar
          </Button>
        )}
        {editable && can('service_orders.assign') && (
          <Button variant="outline" onClick={() => setDialog('assign')}>
            <UserCog /> Técnico
          </Button>
        )}
        {open && can('service_orders.cancel') && (
          <Button variant="ghost" className="text-destructive" onClick={cancel}>
            <Ban /> Cancelar
          </Button>
        )}
      </div>

      {order.overdue && (
        <div className="mb-5">
          <FormAlert message={`Atrasada: prometida para ${formatDateTime(order.promisedAt)}.`} />
        </div>
      )}
      {order.status === 'awaiting_approval' && order.approvalStatus === 'rejected' && (
        <div className="mb-5">
          <FormAlert variant="info" message="O cliente recusou o orçamento. Conclua a OS com o que foi feito (por exemplo, a taxa de diagnóstico) ou cancele." />
        </div>
      )}
      {order.status === 'cancelled' && order.cancelReason && (
        <div className="mb-5">
          <FormAlert message={`Cancelada em ${formatDateTime(order.cancelledAt)}: ${order.cancelReason}`} />
        </div>
      )}

      <Tabs defaultValue="summary">
        <TabsList variant="line" className="mb-5">
          <TabsTrigger value="summary">Resumo</TabsTrigger>
          <TabsTrigger value="items">Peças e serviços ({order.items.length})</TabsTrigger>
          <TabsTrigger value="progress">Andamento</TabsTrigger>
          {can('service_orders.audit') && <TabsTrigger value="history">Histórico</TabsTrigger>}
        </TabsList>

        <TabsContent value="summary">
          <div className="grid gap-5 lg:grid-cols-2">
            <Card>
              <CardHeader>
                <CardTitle>Atendimento</CardTitle>
              </CardHeader>
              <CardContent>
                <dl>
                  <Info label="Cliente">
                    <Link to={`/registry/partners/${order.customerId}`} className="hover:text-primary">
                      {customerName}
                    </Link>
                  </Info>
                  <Info label="Contato">{[order.contactName, order.contactPhone && formatPhone(order.contactPhone)].filter(Boolean).join(' · ')}</Info>
                  <Info label="Técnico">{order.technicianId && (users.get(order.technicianId) ?? 'Atribuído')}</Info>
                  <Info label="Atendente">{order.attendantId && users.get(order.attendantId)}</Info>
                  <Info label="Local">{LOCATIONS.find((item) => item.value === order.serviceLocation)?.label}</Info>
                  <Info label="Prazo">{order.promisedAt && <span className={cn(order.overdue && 'font-medium text-red-600')}>{formatDateTime(order.promisedAt)}</span>}</Info>
                  {order.approvalStatus && (
                    <Info label="Orçamento">
                      {order.approvalStatus === 'pending'
                        ? 'Aguardando o cliente'
                        : `${order.approvalStatus === 'approved' ? 'Aprovado' : 'Recusado'} por ${order.approvedByName ?? 'cliente'} em ${formatDateTime(order.approvedAt)}${order.approvalChannel ? ` (${APPROVAL_CHANNELS.find((item) => item.value === order.approvalChannel)?.label ?? order.approvalChannel})` : ''}`}
                    </Info>
                  )}
                  <Info label="Garantia">{order.warrantyUntil ? `${order.warrantyDays} dias, até ${formatDate(order.warrantyUntil)}` : `${order.warrantyDays} dias`}</Info>
                </dl>
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Problema e solução</CardTitle>
              </CardHeader>
              <CardContent>
                <dl>
                  <Info label="Relatado">{order.reportedIssue}</Info>
                  <Info label="Diagnóstico">{order.diagnosis}</Info>
                  <Info label="Solução">{order.solution}</Info>
                  <Info label="Obs. ao cliente">{order.customerNotes}</Info>
                  <Info label="Obs. internas">{order.internalNotes}</Info>
                </dl>
              </CardContent>
            </Card>
            {order.equipments.map((equipment, index) => (
              <Card key={equipment.id ?? index}>
                <CardHeader>
                  <CardTitle>
                    {equipment.equipmentType} {[equipment.brand, equipment.model].filter(Boolean).join(' ')}
                  </CardTitle>
                </CardHeader>
                <CardContent>
                  <dl>
                    <Info label="Número de série">{equipment.serialNumber}</Info>
                    {equipment.imei && <Info label="IMEI">{equipment.imei}</Info>}
                    <Info label="Acessórios">{equipment.accessories}</Info>
                    <Info label="Estado">{equipment.condition}</Info>
                    {equipment.passwordHint && <Info label="Senha">{equipment.passwordHint}</Info>}
                  </dl>
                </CardContent>
              </Card>
            ))}
            <AnswersCard answers={order.answers} />
            <div className="lg:col-span-2">
              <AttachmentsCard orderId={order.id} editable={order.status !== 'cancelled'} />
            </div>
            {(order.customerSignatureUrl || order.technicianSignatureUrl) && (
              <Card>
                <CardHeader>
                  <CardTitle>Assinaturas</CardTitle>
                </CardHeader>
                <CardContent className="grid grid-cols-2 gap-4">
                  {order.customerSignatureUrl && (
                    <div className="space-y-1 text-center text-xs text-muted-foreground">
                      <SafeImage src={order.customerSignatureUrl} className="h-24 w-full rounded border border-border object-contain" />
                      Cliente
                    </div>
                  )}
                  {order.technicianSignatureUrl && (
                    <div className="space-y-1 text-center text-xs text-muted-foreground">
                      <SafeImage src={order.technicianSignatureUrl} className="h-24 w-full rounded border border-border object-contain" />
                      Técnico
                    </div>
                  )}
                </CardContent>
              </Card>
            )}
            {can('fiscal.read') && (import.meta.env.VITE_FISCAL_NEXT === 'true' ? (
              order.salesOrderId && can('sales.read') ? (
                <SaleTaxes key={order.salesOrderId + order.status} serviceOrderId={order.id} saleId={order.salesOrderId} storeId={order.storeId} completed={order.status === 'delivered'} />
              ) : (
                <p className="text-sm text-muted-foreground">{order.salesOrderId ? 'A conferência exige acesso às vendas.' : 'A conferência de serviços fica disponível após a entrega da OS com venda vinculada.'}</p>
              )
            ) : (
              <>
                <FiscalSection source="service_order" sourceId={order.id} sourceStatus={order.status} warnings={(settings) => serviceCodeWarnings(order, settings.nfse.nationalCode)} />
                {order.items.some((item) => item.kind === 'product') && (
                  <FiscalSection source="service_order_nfe" sourceId={order.id} sourceStatus={order.status} />
                )}
              </>
            ))}
          </div>
        </TabsContent>

        <TabsContent value="items">
          <div className="grid gap-5 lg:grid-cols-[1fr_320px]">
            <Card>
              {order.items.length === 0 ? (
                <CardContent className="py-10 text-center text-sm text-muted-foreground">Nenhuma peça ou serviço.</CardContent>
              ) : (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Item</TableHead>
                      <TableHead className="text-end">Qtd.</TableHead>
                      <TableHead className="text-end">Preço</TableHead>
                      <TableHead className="text-end">Desconto</TableHead>
                      <TableHead className="text-end">Total</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {order.items.map((item) => (
                      <TableRow key={item.id ?? item.line}>
                        <TableCell>
                          <div className="font-medium text-foreground">{item.description}</div>
                          <div className="flex items-center gap-2">
                            <Badge variant={item.kind === 'service' ? 'info' : 'secondary'}>
                              {item.kind === 'service' ? 'Serviço' : 'Peça'}
                            </Badge>
                            {item.kind === 'service' && (
                              <span className="text-xs text-muted-foreground">{item.serviceCode ? `cód. ${formatServiceCode(item.serviceCode)}` : 'sem código de serviço'}</span>
                            )}
                            {item.stockApplied && <span className="text-xs text-muted-foreground">baixada do estoque</span>}
                          </div>
                        </TableCell>
                        <TableCell className="text-end">{formatQuantity(item.quantity)}</TableCell>
                        <TableCell className="text-end">{formatMoney(item.unitPrice)}</TableCell>
                        <TableCell className="text-end">{toNumber(item.discountAmount) > 0 ? formatMoney(item.discountAmount) : '—'}</TableCell>
                        <TableCell className="text-end font-medium text-foreground">{formatMoney(item.total)}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Totais</CardTitle>
              </CardHeader>
              <CardContent className="space-y-1.5 text-sm">
                <div className="flex justify-between">
                  <span className="text-muted-foreground">Peças</span>
                  <span className="text-foreground">{formatMoney(order.subtotalProducts)}</span>
                </div>
                <div className="flex justify-between">
                  <span className="text-muted-foreground">Serviços</span>
                  <span className="text-foreground">{formatMoney(order.subtotalServices)}</span>
                </div>
                {toNumber(order.discountAmount) > 0 && (
                  <div className="flex justify-between">
                    <span className="text-muted-foreground">Desconto</span>
                    <span className="text-foreground">− {formatMoney(order.discountAmount)}</span>
                  </div>
                )}
                {toNumber(order.otherAmount) > 0 && (
                  <div className="flex justify-between">
                    <span className="text-muted-foreground">Outros</span>
                    <span className="text-foreground">{formatMoney(order.otherAmount)}</span>
                  </div>
                )}
                <div className="flex justify-between border-t border-border pt-2 text-base font-semibold">
                  <span className="text-foreground">Total</span>
                  <span className="text-foreground">{formatMoney(order.total)}</span>
                </div>
                {toNumber(order.paidAmount) > 0 && (
                  <div className="flex justify-between text-green-600">
                    <span>Recebido</span>
                    <span>{formatMoney(order.paidAmount)}</span>
                  </div>
                )}
                {order.payments.map((payment) => (
                  <div key={payment.id} className="flex justify-between pl-3 text-xs text-muted-foreground">
                    <span>
                      {payment.paymentMethodName}
                      {payment.installments > 1 && ` em ${payment.installments}x`}
                    </span>
                    <span>{formatMoney(payment.amount)}</span>
                  </div>
                ))}
              </CardContent>
            </Card>
          </div>
        </TabsContent>

        <TabsContent value="progress">
          <Card>
            <CardContent>
              <ol className="relative space-y-5 border-s border-border ps-6">
                {[...order.history].reverse().map((change) => (
                  <li key={change.id}>
                    <span className="absolute -start-1.5 mt-1.5 size-3 rounded-full border-2 border-background bg-primary" />
                    <div className="flex flex-wrap items-center gap-2 text-sm">
                      <StatusBadge status={change.toStatus} label={STATUS_LABEL[change.toStatus]} />
                      <span className="text-muted-foreground">{formatDateTime(change.changedAt)}</span>
                      {change.createdBy && users.get(change.createdBy) && <span className="text-muted-foreground">· {users.get(change.createdBy)}</span>}
                    </div>
                    {change.notes && <p className="mt-1 text-sm text-muted-foreground">{change.notes}</p>}
                  </li>
                ))}
              </ol>
            </CardContent>
          </Card>
        </TabsContent>

        {can('service_orders.audit') && (
          <TabsContent value="history">
            <Card>
              <CardContent>
                <AuditTimeline resource="service-orders" id={order.id} labels={FIELDS} />
              </CardContent>
            </Card>
          </TabsContent>
        )}
      </Tabs>

      <ApprovalDialog order={dialog === 'approval' ? { ...order, customerName } : null} onOpenChange={() => setDialog(null)} onDone={refreshed} />
      <CompleteDialog order={dialog === 'complete' ? order : null} defaults={order} onOpenChange={() => setDialog(null)} onDone={refreshed} />
      <DeliverDialog order={dialog === 'deliver' ? order : null} onOpenChange={() => setDialog(null)} onDone={refreshed} />
      <AssignDialog order={dialog === 'assign' ? order : null} current={order.technicianId} onOpenChange={() => setDialog(null)} onDone={refreshed} />
    </div>
  );
}

/** The código de serviço of the NFS-e (docs/11 §11.2): one per nota, from the services or the default */
export function serviceCodeWarnings(order: Pick<ServiceOrder, 'items'>, fallback: string | null): string[] {
  const services = order.items.filter((item) => item.kind === 'service');
  if (services.length === 0) return [];
  const codes = [...new Set(services.map((item) => item.serviceCode).filter((code): code is string => !!code))];
  const missing = services.filter((item) => !item.serviceCode).map((item) => item.description);
  const out: string[] = [];
  if (codes.length > 1) {
    out.push(`Os serviços têm códigos diferentes (${codes.map(formatServiceCode).join(', ')}) e a NFS-e tem um só: separe-os em ordens de serviço diferentes.`);
  }
  if (missing.length > 0) {
    const names = missing.join(', ');
    if (codes.length === 0 && !fallback) out.push(`Sem código de serviço: ${names}. Cadastre o código no serviço ou o código padrão em Configurações › Fiscal.`);
    else if (codes.length === 0) out.push(`Sem código de serviço no cadastro: ${names}. A NFS-e sai com o código padrão ${formatServiceCode(fallback)}.`);
  }
  return out;
}
