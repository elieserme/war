import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { api, ApiError } from '@/api/client';
import { reportDateTime } from '@/api/report-calendar';
import { useAuth } from '@/auth/auth-context';
import { AlertTriangle, Clock } from '@/components/icons';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Button } from '@/components/ui/button';
import { formatMoney } from '@/shared/format';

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
    status: 'pending' | 'authorized' | 'rejected' | 'error' | 'cancelling' | 'cancelled';
    number: string | null;
    environment: 'homologacao' | 'producao';
  } | null;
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

const DAY = 24 * 60 * 60 * 1000;

/** The day of an instant (due date, period, trial) in the zone of the browser, not of UTC. */
export const formatDay = (instant: string | null | undefined) =>
  instant ? new Date(instant).toLocaleDateString('pt-BR') : '—';

/** The whole days left until the instant, never below 0. */
export const daysLeft = (instant: string | null, now = Date.now()): number =>
  instant ? Math.max(0, Math.ceil((new Date(instant).getTime() - now) / DAY)) : 0;

/** The subscription of the company, shared by the page and the banner (404: none). */
export function useSubscription(enabled = true) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['subscription', company?.id],
    queryFn: ({ signal }) => api.get<Subscription>('/billing/subscription', undefined, { signal }),
    enabled: enabled && Boolean(company?.id),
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
      const when = left === 0 ? 'hoje' : left === 1 ? 'amanhã' : `em ${left} dias`;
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
export type MonthlyAccess = {
  status: 'current' | 'grace' | 'read_only';
  dueAt?: string | null;
  readOnlyAt?: string | null;
};

export function monthlyBanner(access: MonthlyAccess) {
  if (access.status === 'current') return null;
  const locked = access.status === 'read_only';
  return {
    title: locked ? 'Assinatura somente para leitura' : 'Mensalidade em aberto',
    text: locked
      ? 'As consultas continuam disponíveis. As gravações e o envio das operações offline serão retomados após a confirmação dos pagamentos em atraso.'
      : `A mensalidade venceu em ${reportDateTime(access.dueAt)}. Regularize até ${reportDateTime(access.readOnlyAt)} (São Paulo) para continuar gravando dados.`,
    danger: locked,
    pay: false,
  };
}

export function SubscriptionBanner() {
  const { can, company, user } = useAuth();
  const access = useQuery({
    queryKey: ['billing-access', company?.id, user?.id],
    queryFn: ({signal}) => api.get<MonthlyAccess>('/billing/access', undefined, {signal}),
    enabled: Boolean(company?.id),
    retry: false,
    gcTime: 0,
    refetchInterval: query => query.state.error instanceof ApiError && query.state.error.status === 404 ? false : 60_000,
  });
  const { data } = useSubscription(access.error instanceof ApiError && access.error.status === 404);
  const banner = access.data ? monthlyBanner(access.data) : bannerOf(data);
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
        <Button asChild size="sm" variant={banner.danger ? 'destructive' : 'default'}>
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
