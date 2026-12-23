/**
 * A title (/finance/titles/:id): the partner, category and document behind it, the installments
 * with the settlement of each, cancel (without settlements) and the history.
 */
import { ReactNode, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Ban, HandCoins, Pencil, Trash2 } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type FinancialTitle, outstanding, INSTALLMENT_STATUS, TITLE_KIND, TITLE_STATUS, titleSource, useCategories, usePartnerName } from '@/api/finance';
import { usePaymentMethods } from '@/api/sales';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { formatDate, formatMoney, today, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { AuditTimeline } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { invalidateFinance, type Settleable, SettleDialog } from './settle-dialog';

const REPEAT_LABEL = { weekly: 'semanal', monthly: 'mensal', yearly: 'anual' } as const;

function Info({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[130px_1fr] gap-3 py-1.5 text-sm">
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 whitespace-pre-line break-words text-foreground">{children || '—'}</dd>
    </div>
  );
}

export function TitlePage() {
  const { id } = useParams();
  const navigate = useNavigate();
  const { can, company } = useAuth();
  const { stores } = useStore();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const methods = usePaymentMethods();
  const reason = useRef('');
  const [settling, setSettling] = useState<Settleable | null>(null);
  const query = useQuery({
    queryKey: ['financial-titles', company?.id, id],
    queryFn: ({ signal }) => api.get<FinancialTitle>(`/financial-titles/${id}`, undefined, { signal }),
  });
  const title = query.data;
  const partner = usePartnerName(title?.partnerId);
  const categories = useCategories(title?.kind === 'payable' ? 'expense' : 'income');

  if (query.isLoading) return <Skeleton className="h-96" />;
  if (!title) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;

  const source = titleSource(title);
  const settled = toNumber(title.paidAmount) > 0;
  const open = title.status === 'open' || title.status === 'partial';
  const back = title.kind === 'receivable' ? '/finance/receivables' : '/finance/payables';
  const category = categories.data?.find((each) => each.id === title.categoryId);

  const cancel = () =>
    confirm({
      title: `Cancelar ${title.code}?`,
      description: (
        <span className="mt-2 block space-y-2">
          <Label htmlFor="title-cancel-reason">Motivo</Label>
          <Textarea id="title-cancel-reason" onChange={(event) => (reason.current = event.target.value)} />
        </span>
      ),
      confirmLabel: 'Cancelar título',
      destructive: true,
      action: () =>
        api.post(`/financial-titles/${id}/cancel`, { reason: reason.current || null }).then(() => {
          invalidateFinance(queryClient);
          toast.success('Título cancelado.');
        }),
    });
  const remove = () =>
    confirm({
      title: `Excluir ${title.code}?`,
      confirmLabel: 'Excluir',
      destructive: true,
      action: () =>
        api.delete(`/financial-titles/${id}`).then(() => {
          invalidateFinance(queryClient);
          toast.success('Título excluído.');
          navigate(back);
        }),
    });

  return (
    <div>
      <PageToolbar
        title={
          <span className="flex flex-wrap items-center gap-3">
            {title.code} <StatusBadge status={title.status} label={TITLE_STATUS[title.status]} />
          </span>
        }
        description={`${TITLE_KIND[title.kind]} · ${title.description}`}
      />
      <div className="mb-5 flex flex-wrap gap-2">
        {!source && title.status === 'open' && !settled && can('financial_titles.update') && (
          <Button asChild variant="outline">
            <Link to={`/finance/titles/${title.id}/edit`}>
              <Pencil /> Editar
            </Link>
          </Button>
        )}
        {!source && open && !settled && can('financial_titles.cancel') && (
          <Button variant="ghost" className="text-destructive" onClick={cancel}>
            <Ban /> Cancelar
          </Button>
        )}
        {!source && title.status === 'open' && !settled && can('financial_titles.delete') && (
          <Button variant="ghost" className="text-destructive" onClick={remove}>
            <Trash2 /> Excluir
          </Button>
        )}
      </div>
      {source && (
        <div className="mb-5">
          <FormAlert
            variant="info"
            message={
              <>
                Gerado por {source.label.toLowerCase()}:{' '}
                <Link to={source.to} className="font-medium underline">
                  abrir o documento
                </Link>
                {title.sourceType === 'purchase_return' ? '. Registre a baixa somente ao receber o reembolso.' : '. Alterações e cancelamento são feitos nele.'}
              </>
            }
          />
        </div>
      )}
      {title.cancelReason && (
        <div className="mb-5">
          <FormAlert message={`Cancelado: ${title.cancelReason}`} />
        </div>
      )}

      <div className="grid items-start gap-5 lg:grid-cols-[1fr_340px]">
        <div className="min-w-0 space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Parcelas</CardTitle>
            </CardHeader>
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Parcela</TableHead>
                  <TableHead>Vencimento</TableHead>
                  <TableHead className="text-end">Valor</TableHead>
                  <TableHead className="text-end">Pago</TableHead>
                  <TableHead className="text-end">Abatimento</TableHead>
                  <TableHead>Situação</TableHead>
                  <TableHead />
                </TableRow>
              </TableHeader>
              <TableBody>
                {title.installments.map((installment) => {
                  const remaining = outstanding(installment.amount, installment.paidAmount, installment);
                  const overdue = remaining > 0 && installment.status !== 'cancelled' && installment.dueDate < today();
                  return (
                    <TableRow key={installment.id}>
                      <TableCell>
                        {installment.installmentNumber}/{installment.installmentsCount}
                      </TableCell>
                      <TableCell className={overdue ? 'font-medium text-red-600' : undefined}>{formatDate(installment.dueDate)}</TableCell>
                      <TableCell className="text-end">{formatMoney(installment.amount)}</TableCell>
                      <TableCell className="text-end">
                        {toNumber(installment.paidAmount) > 0 ? formatMoney(installment.paidAmount) : '—'}
                        {installment.paidAt && (
                          <div className="text-xs text-muted-foreground">
                            {formatDate(installment.paidAt)} {methods.data?.find((method) => method.id === installment.paymentMethodId)?.name}
                          </div>
                        )}
                      </TableCell>
                      <TableCell className="text-end">{formatMoney(installment.creditedAmount ?? '0')}</TableCell>
                      <TableCell>
                        <StatusBadge status={overdue ? 'overdue' : (installment.status ?? 'open')} label={overdue ? 'Vencida' : INSTALLMENT_STATUS[installment.status ?? 'open']} />
                      </TableCell>
                      <TableCell className="text-end">
                        {remaining > 0 && open && can('financial_titles.settle') && (
                          <Button
                            size="sm"
                            variant="outline"
                            onClick={() =>
                              setSettling({
                                id: installment.id!,
                                kind: title.kind,
                                storeId: title.storeId,
                                label: `${title.code} · ${installment.installmentNumber}/${installment.installmentsCount}`,
                                dueDate: installment.dueDate,
                                remaining: remaining.toFixed(2),
                              })
                            }
                          >
                            <HandCoins /> {title.kind === 'receivable' ? 'Receber' : 'Pagar'}
                          </Button>
                        )}
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          </Card>
          {can('financial_titles.audit') && (
            <Card>
              <CardHeader>
                <CardTitle>Histórico</CardTitle>
              </CardHeader>
              <CardContent>
                <AuditTimeline resource="financial-titles" id={title.id} />
              </CardContent>
            </Card>
          )}
        </div>
        <Card>
          <CardContent className="pt-5">
            <dl>
              <Info label={title.kind === 'receivable' ? 'Cliente' : 'Fornecedor'}>
                {title.partnerId && (
                  <Link to={`/registry/partners/${title.partnerId}`} className="hover:text-primary">
                    {partner ?? '…'}
                  </Link>
                )}
              </Info>
              <Info label="Categoria">{category && `${category.code ?? ''} ${category.name}`}</Info>
              {stores.length > 1 && <Info label="Loja">{stores.find((store) => store.id === title.storeId)?.name ?? 'Empresa'}</Info>}
              <Info label="Emissão">{formatDate(title.issueDate)}</Info>
              <Info label="Documento">{title.documentNumber}</Info>
              {title.recurrence && (
                <Info label="Repetição">
                  {title.recurrence.number} de {title.recurrence.count}, {REPEAT_LABEL[title.recurrence.frequency]}
                  {title.recurrence.firstTitleId !== title.id && (
                    <>
                      {' · '}
                      <Link to={`/finance/titles/${title.recurrence.firstTitleId}`} className="hover:text-primary">
                        ver o primeiro
                      </Link>
                    </>
                  )}
                </Info>
              )}
              <Info label="Observações">{title.notes}</Info>
            </dl>
            <div className="mt-3 space-y-1.5 border-t border-border pt-3 text-sm">
              <div className="flex justify-between">
                <span className="text-muted-foreground">Total</span>
                <span className="font-semibold text-foreground">{formatMoney(title.totalAmount)}</span>
              </div>
              <div className="flex justify-between">
                <span className="text-muted-foreground">{title.kind === 'receivable' ? 'Recebido' : 'Pago'}</span>
                <span className="text-green-600">{formatMoney(title.paidAmount)}</span>
              </div>
              {toNumber(title.creditedAmount) > 0 && (
                <div className="flex justify-between">
                  <span className="text-muted-foreground">Abatimentos</span>
                  <span>{formatMoney(title.creditedAmount)}</span>
                </div>
              )}
              <div className="flex justify-between">
                <span className="text-muted-foreground">Em aberto</span>
                <span className="font-medium text-foreground">{title.status === 'cancelled' ? '—' : formatMoney(outstanding(title.totalAmount, title.paidAmount, title))}</span>
              </div>
            </div>
          </CardContent>
        </Card>
      </div>
      <SettleDialog target={settling} onOpenChange={(value) => !value && setSettling(null)} />
    </div>
  );
}
