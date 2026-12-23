/**
 * Configurações > Assinatura (10 §4.1): the plan of the company, its trial or period, the usage
 * against the limits, the change of plan, and the invoices with "Pagar" (card or Pix in the
 * page, invoice-payment.tsx), the receipt and the NFS-e of decisao.net (11 §8; billing.manage,
 * the owner); ?pay=<invoice> opens the payment (the banner). Also the banner of every page.
 */
import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { AnnualSeats, type SeatQuote } from './annual-seats';
import { BusinessTrial } from './business-trial';
import { AnnualSeatHistory } from './annual-seat-history';
import { RefundReviews } from './refund-reviews';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { formatCnpj } from '@/shared/documents';
import { formatDateTime, formatMoney } from '@/shared/format';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Check,
  FileText,
  LoaderCircle,
  Printer,
  Receipt,
} from '@/components/icons';
import { useSearchParams } from 'react-router';
import { toast } from 'sonner';
import { cn } from '@/lib/utils';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Skeleton } from '@/components/ui/skeleton';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import {
  bannerOf,
  daysLeft,
  formatDay,
  SubscriptionBanner,
  useSubscription,
  type Invoice,
  type Plan,
  type Subscription,
} from '@/components/erp/subscription-banner';
import { openExternalTab } from '@/shared/url';
import { InvoicePaymentDialog } from './invoice-payment';

export { bannerOf, daysLeft, SubscriptionBanner, useSubscription };
export type { Invoice, Plan, Subscription };

const NFSE_LABEL: Record<NonNullable<Invoice['nfse']>['status'], string> = {
  pending: 'em emissão',
  authorized: 'autorizada',
  rejected: 'rejeitada',
  error: 'com erro',
  cancelling: 'cancelando',
  cancelled: 'cancelada',
};

/** The NFS-e has its files (authorized, or cancelled after it) */
const hasNFSe = (i: Invoice) =>
  !!i.nfse && ['authorized', 'cancelling', 'cancelled'].includes(i.nfse.status);

/** Opens the PDF or the XML of the NFS-e of the invoice (a link to the storage) */
async function openNFSe(invoice: Invoice, kind: 'pdf' | 'xml') {
  try {
    await openExternalTab(
      async () =>
        (
          await api.get<{ url: string; fileName: string }>(
            `/billing/invoices/${encodeURIComponent(invoice.id)}/nfse/${kind}`,
          )
        ).url,
    );
  } catch (e) {
    toast.error(errorMessage(e));
  }
}

export const SUBSCRIPTION_STATUS: Record<
  Subscription['status'],
  {
    label: string;
    variant: 'primary' | 'success' | 'warning' | 'destructive' | 'secondary';
  }
> = {
  trialing: { label: 'Teste grátis', variant: 'primary' },
  active: { label: 'Em dia', variant: 'success' },
  past_due: { label: 'Fatura vencida', variant: 'warning' },
  read_only: { label: 'Somente leitura', variant: 'destructive' },
  canceled: { label: 'Cancelada', variant: 'secondary' },
};

const PAYMENT_METHOD: Record<string, string> = {
  pix: 'Pix',
  credit_card: 'Cartão de crédito',
  debit_card: 'Cartão de débito',
  boleto: 'Boleto',
  account_money: 'Saldo Mercado Pago',
  manual: 'Pago por fora',
  credit: 'Créditos',
};

const methodLabel = (method: string | null) =>
  method ? (PAYMENT_METHOD[method] ?? method) : '—';

const limitText = (n: number | null, one: string, many: string) =>
  n === null ? `${many} sem limite` : `até ${n} ${n === 1 ? one : many}`;

function Usage({
  label,
  used,
  max,
}: {
  label: string;
  used: number;
  max: number | null;
}) {
  const ratio = max === null ? 0 : Math.min(1, used / max);
  const over = max !== null && used > max;
  return (
    <div className="flex flex-col gap-1.5">
      <div className="flex items-baseline justify-between text-sm">
        <span className="text-muted-foreground">{label}</span>
        <span
          className={cn('font-medium tabular-nums', over && 'text-destructive')}
        >
          {used} {max === null ? '· sem limite' : `de ${max}`}
        </span>
      </div>
      <div className="h-2 overflow-hidden rounded-full bg-muted">
        <div
          className={cn(
            'h-full rounded-full',
            over
              ? 'bg-destructive'
              : ratio >= 0.8
                ? 'bg-amber-500'
                : 'bg-primary',
          )}
          style={{
            width: `${max === null ? 0 : Math.max(ratio * 100, used > 0 ? 4 : 0)}%`,
          }}
        />
      </div>
    </div>
  );
}

function InvoiceStatus({ invoice }: { invoice: Invoice }) {
  if (invoice.status === 'open') {
    return new Date(invoice.dueAt) < new Date() ? (
      <Badge variant="destructive">Vencida</Badge>
    ) : (
      <Badge variant="primary">Em aberto</Badge>
    );
  }
  if (invoice.status === 'refunded')
    return <Badge variant="secondary">Reembolsada</Badge>;
  if (Number(invoice.refunded) > 0)
    return <Badge variant="warning">Reembolso parcial</Badge>;
  return <Badge variant="success">Paga</Badge>;
}

const period = (i: Invoice) =>
  `${formatDay(i.periodStart)} a ${formatDay(i.periodEnd)}`;

/** The receipt of a paid invoice, to print. */
function ReceiptDialog({
  invoice,
  onClose,
}: {
  invoice: Invoice;
  onClose: () => void;
}) {
  const { company } = useAuth();
  const rows: [string, string][] = [
    [
      'Empresa',
      `${invoice.companyName}${company ? ` · CNPJ ${formatCnpj(company.cnpj)}` : ''}`,
    ],
    ['Fatura', String(invoice.number)],
    ['Plano', invoice.plan.name],
    ['Período', period(invoice)],
    ['Valor do plano', formatMoney(invoice.amount)],
  ];
  if (Number(invoice.discount) > 0)
    rows.push(['Desconto', `− ${formatMoney(invoice.discount)}`]);
  if (Number(invoice.creditApplied) > 0)
    rows.push(['Créditos', `− ${formatMoney(invoice.creditApplied)}`]);
  rows.push(
    ['Total', formatMoney(invoice.total)],
    ['Valor pago', formatMoney(invoice.paidAmount ?? invoice.total)],
    ['Pago em', formatDateTime(invoice.paidAt)],
    ['Forma', methodLabel(invoice.paymentMethod)],
  );
  if (invoice.paymentId)
    rows.push(['Pagamento Mercado Pago', invoice.paymentId]);
  if (Number(invoice.refunded) > 0)
    rows.push(['Reembolsado', formatMoney(invoice.refunded)]);
  if (invoice.nfse)
    rows.push([
      'NFS-e',
      [invoice.nfse.number, NFSE_LABEL[invoice.nfse.status]]
        .filter(Boolean)
        .join(' · '),
    ]);
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Comprovante de pagamento</DialogTitle>
        </DialogHeader>
        <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-2 text-sm">
          {rows.map(([label, value]) => (
            <div key={label} className="contents">
              <dt className="text-muted-foreground">{label}</dt>
              <dd className="text-right font-medium tabular-nums">{value}</dd>
            </div>
          ))}
        </dl>
        <DialogFooter className="print:hidden">
          {hasNFSe(invoice) && (
            <>
              <Button variant="outline" onClick={() => openNFSe(invoice, 'xml')}>
                XML da NFS-e
              </Button>
              <Button variant="outline" onClick={() => openNFSe(invoice, 'pdf')}>
                <FileText /> NFS-e
              </Button>
            </>
          )}
          <Button variant="outline" onClick={() => window.print()}>
            <Printer /> Imprimir
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

function Invoices({ manage }: { manage: boolean }) {
  const [receipt, setReceipt] = useState<Invoice | null>(null);
  const invoices = useQuery({
    queryKey: ['billing-invoices'],
    queryFn: () => api.get<Invoice[]>('/billing/invoices?size=36'),
    enabled: manage,
  });
  const [params, setParams] = useSearchParams();
  const paying =
    invoices.data?.find(
      (i) => i.id === params.get('pay') && i.status === 'open',
    ) ?? null;
  const pay = (invoice: Invoice | null) =>
    setParams(invoice ? { pay: invoice.id } : {}, { replace: true });
  if (!manage) return null;
  return (
    <>
      <h2 className="mt-2 text-lg font-semibold">Faturas</h2>
      {invoices.isError && <FormAlert message={errorMessage(invoices.error)} />}
      <Card className="py-0">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Fatura</TableHead>
              <TableHead>Período</TableHead>
              <TableHead>Vencimento</TableHead>
              <TableHead className="text-right">Total</TableHead>
              <TableHead>Situação</TableHead>
              <TableHead className="w-0" />
            </TableRow>
          </TableHeader>
          <TableBody>
            {invoices.isLoading && (
              <TableRow>
                <TableCell colSpan={6}>
                  <Skeleton className="h-6 w-full" />
                </TableCell>
              </TableRow>
            )}
            {invoices.data?.length === 0 && (
              <TableRow>
                <TableCell
                  colSpan={6}
                  className="py-6 text-center text-muted-foreground"
                >
                  A primeira fatura sai 5 dias antes do fim do teste grátis.
                </TableCell>
              </TableRow>
            )}
            {invoices.data?.map((invoice) => (
              <TableRow key={invoice.id}>
                <TableCell className="font-medium">
                  {invoice.number}
                  <span className="block text-xs font-normal text-muted-foreground">
                    {invoice.plan.name}
                  </span>
                </TableCell>
                <TableCell>{period(invoice)}</TableCell>
                <TableCell>{formatDay(invoice.dueAt)}</TableCell>
                <TableCell className="text-right tabular-nums">
                  {formatMoney(invoice.total)}
                </TableCell>
                <TableCell>
                  <InvoiceStatus invoice={invoice} />
                </TableCell>
                <TableCell className="text-right">
                  {invoice.status === 'open' ? (
                    <Button size="sm" onClick={() => pay(invoice)}>
                      Pagar
                    </Button>
                  ) : (
                    <div className="flex justify-end gap-2">
                      {hasNFSe(invoice) && (
                        <Button
                          size="sm"
                          variant="outline"
                          onClick={() => openNFSe(invoice, 'pdf')}
                        >
                          <FileText /> NFS-e
                        </Button>
                      )}
                      <Button
                        size="sm"
                        variant="outline"
                        onClick={() => setReceipt(invoice)}
                      >
                        <Receipt /> Comprovante
                      </Button>
                    </div>
                  )}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </Card>
      {receipt && (
        <ReceiptDialog invoice={receipt} onClose={() => setReceipt(null)} />
      )}
      {paying && (
        <InvoicePaymentDialog invoice={paying} onClose={() => pay(null)} />
      )}
    </>
  );
}

/** The price of a plan: "Grátis" for the free one (Essencial), else the month's. */
export const planPrice = (price: string) => (Number(price) === 0 ? 'Grátis' : `${formatMoney(price)} por mês`);

export function BillingPage() {
  const { company, user } = useAuth();
  const scope = JSON.stringify([company?.id, user?.id]);
  return (
    <BusinessTrial key={scope} scope={scope} payer={company?.tradeName}>
      <AnnualBillingPage />
    </BusinessTrial>
  );
}

function AnnualBillingPage() {
  const { company, user } = useAuth();
  const [revision, setRevision] = useState(0);
  const scope = JSON.stringify([company?.id, user?.id, revision]);
  const quote = useQuery({
    queryKey: ['annual-seats', company?.id, user?.id],
    queryFn: ({ signal }) =>
      api.get<SeatQuote>(
        '/billing/annual-seats/quote',
        { quantity: 1 },
        { signal },
      ),
    retry: false,
    gcTime: 0,
  });
  if (quote.error instanceof ApiError && quote.error.status === 404)
    return (
      <>
        <RefundReviews key={scope} scope={scope} />
        <PlanBillingPage />
      </>
    );
  return (
    <>
      <PageToolbar description="Vagas adicionais da assinatura anual." />
      <RefundReviews key={scope} scope={scope} />
      {quote.isLoading && <Skeleton className="h-48 w-full" />}
      {quote.isError && (
        <FormAlert
          message={
            quote.error instanceof ApiError && quote.error.status === 403
              ? 'A contratação de vagas exige propriedade ativa em todas as empresas e acesso pela pagadora.'
              : quote.error instanceof ApiError &&
            quote.error.code === 'annual_cycle_unavailable'
              ? 'Não há um ciclo anual ativo para esta empresa pagadora.'
              : errorMessage(quote.error)
          }
        />
      )}
      {quote.isSuccess && (
        <AnnualSeats
          key={JSON.stringify([company?.id, user?.id])}
          storageKey={JSON.stringify(['annual-seat-order', company?.id, user?.id])}
          initial={quote.data}
          onConfirmed={() => setRevision((value) => value + 1)}
          payer={company?.tradeName ?? ''}
        />
      )}
      {(quote.isSuccess ||
        (quote.error instanceof ApiError &&
          quote.error.code === 'annual_cycle_unavailable')) && (
        <AnnualSeatHistory key={scope} scope={scope} />
      )}
    </>
  );
}

function PlanBillingPage() {
  const { can } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const subscription = useSubscription();
  const plans = useQuery({
    queryKey: ['billing-plans'],
    queryFn: () => api.get<Plan[]>('/billing/plans'),
  });
  const manage = can('billing.manage');
  const s = subscription.data;

  const choose = (plan: Plan) => {
    if (!s) return;
    const now =
      s.status === 'trialing' || Number(plan.price) >= Number(s.plan.price);
    const back = plan.id === s.plan.id;
    confirm({
      title: back
        ? `Manter o plano ${plan.name}?`
        : `Mudar para o plano ${plan.name}?`,
      description: back
        ? 'A troca agendada é cancelada.'
        : now
          ? `Vale agora. ${s.status === 'trialing' ? 'O teste grátis continua até o fim.' : 'A próxima fatura já vem com o preço novo.'}`
          : `Vale no fim do período atual${s.periodEnd ? `, em ${formatDay(s.periodEnd)}` : ''}. Até lá, o plano ${s.plan.name} continua.`,
      confirmLabel: back ? 'Manter' : 'Mudar de plano',
      action: async () => {
        const next = await api.put<Subscription>('/billing/subscription/plan', {
          planId: plan.id,
        });
        queryClient.setQueryData(['subscription'], next);
        queryClient.invalidateQueries({ queryKey: ['billing-invoices'] });
        toast.success(
          back
            ? 'Troca cancelada.'
            : next.plan.id === plan.id
              ? `Plano ${plan.name} ativo.`
              : `Plano ${plan.name} agendado.`,
        );
      },
    });
  };

  if (subscription.isError) {
    return (
      <>
        <PageToolbar />
        <FormAlert message={errorMessage(subscription.error)} />
      </>
    );
  }

  return (
    <>
      <PageToolbar description="O plano da empresa, os limites e a cobrança." />
      {!s ? (
        <Skeleton className="h-48 w-full" />
      ) : (
        <div className="grid gap-4 lg:grid-cols-3">
          <Card className="lg:col-span-2">
            <CardHeader>
              <div className="flex flex-wrap items-center gap-2">
                <CardTitle className="text-xl">Plano {s.plan.name}</CardTitle>
                <Badge variant={SUBSCRIPTION_STATUS[s.status].variant}>
                  {SUBSCRIPTION_STATUS[s.status].label}
                </Badge>
              </div>
              <CardDescription>
                {planPrice(s.plan.price)}
                {s.plan.description ? ` · ${s.plan.description}` : ''}
              </CardDescription>
            </CardHeader>
            <CardContent className="flex flex-col gap-4 text-sm">
              {s.status === 'trialing' && s.trialEndsAt && Number(s.plan.price) > 0 && (
                <p>
                  Teste grátis até <strong>{formatDay(s.trialEndsAt)}</strong> (
                  {daysLeft(s.trialEndsAt) === 1
                    ? 'falta 1 dia'
                    : `faltam ${daysLeft(s.trialEndsAt)} dias`}
                  ).
                </p>
              )}
              {s.periodEnd && s.status !== 'trialing' && (
                <p>
                  Período atual: {formatDay(s.periodStart)} a{' '}
                  {formatDay(s.periodEnd)}.
                </p>
              )}
              {s.nextPlan && (
                <p className="text-muted-foreground">
                  No fim do período, a empresa passa para o plano{' '}
                  <strong>{s.nextPlan.name}</strong> (
                  {planPrice(s.nextPlan.price)}).
                </p>
              )}
              {s.discountPercent && (
                <p>
                  Desconto de{' '}
                  <strong>{s.discountPercent.replace('.', ',')}%</strong>
                  {s.discountUntil
                    ? ` nas faturas até ${formatDay(s.discountUntil)}`
                    : ' em todas as faturas'}
                  .
                </p>
              )}
              {s.credit && Number(s.credit) > 0 && (
                <p>
                  Créditos de <strong>{formatMoney(s.credit)}</strong>, abatidos
                  das próximas faturas.
                </p>
              )}
              <p className="text-muted-foreground">
                A fatura de cada mês sai 5 dias antes do vencimento e é paga
                aqui mesmo, por Pix ou cartão (Mercado Pago).
              </p>
            </CardContent>
          </Card>
          <Card>
            <CardHeader>
              <CardTitle>Uso</CardTitle>
              <CardDescription>
                Os convites pendentes contam como usuários. As notas fiscais são as do mês.
              </CardDescription>
            </CardHeader>
            <CardContent className="flex flex-col gap-4">
              <Usage
                label="Usuários"
                used={s.usage.users}
                max={s.plan.maxUsers}
              />
              <Usage
                label="Lojas"
                used={s.usage.stores}
                max={s.plan.maxStores}
              />
              <Usage
                label="Notas fiscais no mês"
                used={s.usage.fiscalDocuments}
                max={s.plan.maxFiscalDocuments}
              />
            </CardContent>
          </Card>
        </div>
      )}
      <Invoices manage={manage} />
      <h2 className="mt-2 text-lg font-semibold">Planos</h2>
      {plans.isError && <FormAlert message={errorMessage(plans.error)} />}
      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
        {(plans.data ?? []).map((plan) => {
          const current = s?.plan.id === plan.id;
          const scheduled = s?.nextPlan?.id === plan.id;
          return (
            <Card
              key={plan.id}
              className={cn(current && 'border-primary ring-1 ring-primary')}
            >
              <CardHeader>
                <div className="flex items-center justify-between gap-2">
                  <CardTitle>{plan.name}</CardTitle>
                  {current && <Badge variant="primary">Atual</Badge>}
                  {scheduled && <Badge variant="warning">Agendado</Badge>}
                </div>
                {plan.description && (
                  <CardDescription>{plan.description}</CardDescription>
                )}
              </CardHeader>
              <CardContent className="flex flex-1 flex-col gap-4">
                <p>
                  <span className="text-2xl font-semibold tabular-nums">
                    {Number(plan.price) === 0 ? 'Grátis' : formatMoney(plan.price)}
                  </span>
                  {Number(plan.price) > 0 && <span className="text-sm text-muted-foreground"> /mês</span>}
                </p>
                <ul className="flex flex-col gap-1.5 text-sm">
                  <li className="flex items-center gap-2">
                    <Check className="size-4 text-primary" />{' '}
                    {limitText(plan.maxUsers, 'usuário', 'usuários')}
                  </li>
                  <li className="flex items-center gap-2">
                    <Check className="size-4 text-primary" />{' '}
                    {limitText(plan.maxStores, 'loja', 'lojas')}
                  </li>
                  <li className="flex items-center gap-2">
                    <Check className="size-4 text-primary" />{' '}
                    {limitText(plan.maxFiscalDocuments, 'nota fiscal', 'notas fiscais')}
                    {plan.maxFiscalDocuments !== null && ' por mês'}
                  </li>
                </ul>
                {manage && s && (
                  <Button
                    className="mt-auto"
                    variant={current ? 'outline' : 'default'}
                    disabled={
                      (current && !s.nextPlan) ||
                      scheduled ||
                      s.status === 'canceled'
                    }
                    onClick={() => choose(plan)}
                  >
                    {current
                      ? s.nextPlan
                        ? 'Manter este plano'
                        : 'Plano atual'
                      : scheduled
                        ? 'Agendado'
                        : 'Escolher'}
                  </Button>
                )}
              </CardContent>
            </Card>
          );
        })}
        {plans.isLoading && (
          <LoaderCircle className="size-5 animate-spin text-muted-foreground" />
        )}
      </div>
    </>
  );
}
