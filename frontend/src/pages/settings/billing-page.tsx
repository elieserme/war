/**
 * Configurações > Assinatura (10 §4.1): the plan of the company, its trial or period, the usage
 * against the limits, the change of plan, and the invoices with "Pagar" (card or Pix in the
 * page, invoice-payment.tsx), the receipt and the NFS-e of decisao.net (11 §8; billing.manage,
 * the owner); ?pay=<invoice> opens the payment (the banner). Also the banner of every page.
 */
import { useState } from 'react';
import { api, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { formatCnpj } from '@/shared/documents';
import { formatDateTime, formatMoney } from '@/shared/format';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  Check,
  Clock,
  FileText,
  LoaderCircle,
  Printer,
  Receipt,
} from '@/components/icons';
import { Link, useSearchParams } from 'react-router-dom';
import { toast } from 'sonner';
import { cn } from '@/lib/utils';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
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
import { InvoicePaymentDialog } from './invoice-payment';

export interface Plan {
  id: string;
  code: string;
  name: string;
  description: string | null;
  price: string;
  maxUsers: number | null;
  maxStores: number | null;
  maxFiscalDocuments: number | null;
  isDefault: boolean;
}

export interface Invoice {
  id: string;
  number: number;
  companyName: string;
  plan: { id: string; name: string };
  periodStart: string;
  periodEnd: string;
  amount: string;
  discount: string;
  creditApplied: string;
  total: string;
  refunded: string;
  paidAmount: string | null;
  status: 'open' | 'paid' | 'void' | 'refunded';
  dueAt: string;
  paidAt: string | null;
  paymentMethod: string | null;
  paymentId: string | null;
  /** The latest NFS-e of the invoice, issued by decisao.net */
  nfse: {
    id: string;
    status:
      | 'pending'
      | 'authorized'
      | 'rejected'
      | 'error'
      | 'cancelling'
      | 'cancelled';
    number: string | null;
    environment: 'homologacao' | 'producao';
  } | null;
}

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
    const file = await api.get<{ url: string; fileName: string }>(
      `/billing/invoices/${invoice.id}/nfse/${kind}`,
    );
    window.open(file.url, '_blank', 'noopener');
  } catch (e) {
    toast.error(errorMessage(e));
  }
}

export interface Subscription {
  status: 'trialing' | 'active' | 'past_due' | 'read_only' | 'canceled';
  readOnly: boolean;
  plan: Plan;
  nextPlan: Plan | null;
  trialEndsAt: string | null;
  periodStart: string | null;
  periodEnd: string | null;
  usage: { users: number; stores: number; fiscalDocuments: number };
  discountPercent?: string | null;
  discountUntil?: string | null;
  credit?: string;
  openInvoice?: Invoice | null;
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

const DAY = 24 * 60 * 60 * 1000;

/** The day of an instant (due date, period, trial) in the zone of the browser, not of UTC. */
const formatDay = (instant: string | null | undefined) =>
  instant ? new Date(instant).toLocaleDateString('pt-BR') : '—';

/** The whole days left until the instant, never below 0. */
export const daysLeft = (instant: string | null, now = Date.now()): number =>
  instant
    ? Math.max(0, Math.ceil((new Date(instant).getTime() - now) / DAY))
    : 0;

const limitText = (n: number | null, one: string, many: string) =>
  n === null ? `${many} sem limite` : `até ${n} ${n === 1 ? one : many}`;

/** The subscription of the company, shared by the page and the banner (404: none). */
export function useSubscription() {
  return useQuery({
    queryKey: ['subscription'],
    queryFn: () => api.get<Subscription>('/billing/subscription'),
    retry: false,
    staleTime: 60_000,
  });
}

/** What the banner says, or null: the trial in its last 3 days, an invoice past due, read only. */
export function bannerOf(
  s: Subscription | undefined,
  now = Date.now(),
): { title: string; text: string; danger: boolean; pay: boolean } | null {
  if (!s) return null;
  const invoice = s.openInvoice;
  const owed = invoice
    ? `A fatura ${invoice.number}, de ${formatMoney(invoice.total)}, `
    : 'A fatura ';
  if (s.status === 'read_only') {
    return {
      title: 'Empresa somente leitura',
      text: `${owed}está em aberto: dá para ver e exportar, mas não para gravar até o pagamento.`,
      danger: true,
      pay: !!invoice,
    };
  }
  if (s.status === 'past_due') {
    return {
      title: 'Fatura vencida',
      text: `${owed}venceu${invoice ? ` em ${formatDay(invoice.dueAt)}` : ''}. Pague para não perder o acesso de escrita.`,
      danger: true,
      pay: !!invoice,
    };
  }
  if (s.status === 'trialing' && s.trialEndsAt) {
    const left = daysLeft(s.trialEndsAt, now);
    if (left <= 3) {
      const when =
        left === 0 ? 'hoje' : left === 1 ? 'amanhã' : `em ${left} dias`;
      return {
        title: `O teste grátis acaba ${when}`,
        text: invoice
          ? `${owed}vence em ${formatDay(invoice.dueAt)}. Pague por Pix ou cartão.`
          : `Plano ${s.plan.name}, ${formatMoney(s.plan.price)} por mês.`,
        danger: false,
        pay: !!invoice,
      };
    }
  }
  return null;
}

/** The banner on top of every page while the subscription needs attention. */
export function SubscriptionBanner() {
  const { can } = useAuth();
  const { data } = useSubscription();
  const banner = bannerOf(data);
  if (!banner) return null;
  return (
    <Alert
      variant={banner.danger ? 'destructive' : 'info'}
      className="flex flex-wrap items-center justify-between gap-3"
    >
      <div className="flex min-w-0 items-start gap-3">
        {banner.danger ? (
          <AlertTriangle className="mt-0.5 size-4 shrink-0" />
        ) : (
          <Clock className="mt-0.5 size-4 shrink-0" />
        )}
        <div className="min-w-0">
          <AlertTitle>{banner.title}</AlertTitle>
          <AlertDescription>{banner.text}</AlertDescription>
        </div>
      </div>
      {can('billing.manage') && (
        <Button
          asChild
          size="sm"
          variant={banner.danger ? 'destructive' : 'default'}
        >
          <Link
            to={
              banner.pay && data?.openInvoice
                ? `/settings/billing?pay=${data.openInvoice.id}`
                : '/settings/billing'
            }
          >
            {banner.pay ? 'Pagar a fatura' : 'Ver assinatura'}
          </Link>
        </Button>
      )}
    </Alert>
  );
}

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

export function BillingPage() {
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
                {formatMoney(s.plan.price)} por mês
                {s.plan.description ? ` · ${s.plan.description}` : ''}
              </CardDescription>
            </CardHeader>
            <CardContent className="flex flex-col gap-4 text-sm">
              {s.status === 'trialing' && s.trialEndsAt && (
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
                  {formatMoney(s.nextPlan.price)} por mês).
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
                    {formatMoney(plan.price)}
                  </span>
                  <span className="text-sm text-muted-foreground"> /mês</span>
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
