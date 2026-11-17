/**
 * Configurações > Assinatura (10 §4.1): the plan of the company, its trial or period, the usage
 * against the limits, and the change of plan (billing.manage, the owner). The payment of the
 * invoices comes with the Mercado Pago (P4). Also the subscription banner of every page.
 */
import { api, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { formatDate, formatMoney } from '@/shared/format';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Check, Clock, LoaderCircle } from 'lucide-react';
import { Link } from 'react-router-dom';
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
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';

export interface Plan {
  id: string;
  code: string;
  name: string;
  description: string | null;
  price: string;
  maxUsers: number | null;
  maxStores: number | null;
  isDefault: boolean;
}

export interface Subscription {
  status: 'trialing' | 'active' | 'past_due' | 'read_only' | 'canceled';
  readOnly: boolean;
  plan: Plan;
  nextPlan: Plan | null;
  trialEndsAt: string | null;
  periodStart: string | null;
  periodEnd: string | null;
  usage: { users: number; stores: number };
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

const DAY = 24 * 60 * 60 * 1000;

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
): { title: string; text: string; danger: boolean } | null {
  if (!s) return null;
  if (s.status === 'read_only') {
    return {
      title: 'Empresa somente leitura',
      text: 'A assinatura está pendente: dá para ver e exportar, mas não para gravar. O proprietário regulariza em Assinatura.',
      danger: true,
    };
  }
  if (s.status === 'past_due') {
    return {
      title: 'Fatura vencida',
      text: 'Pague a fatura para não perder o acesso de escrita.',
      danger: true,
    };
  }
  if (s.status === 'trialing' && s.trialEndsAt) {
    const left = daysLeft(s.trialEndsAt, now);
    if (left <= 3) {
      const when =
        left === 0 ? 'hoje' : left === 1 ? 'amanhã' : `em ${left} dias`;
      return {
        title: `O teste grátis acaba ${when}`,
        text: `Plano ${s.plan.name}, ${formatMoney(s.plan.price)} por mês.`,
        danger: false,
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
          <Link to="/settings/billing">Ver assinatura</Link>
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
          : `Vale no fim do período atual${s.periodEnd ? `, em ${formatDate(s.periodEnd)}` : ''}. Até lá, o plano ${s.plan.name} continua.`,
      confirmLabel: back ? 'Manter' : 'Mudar de plano',
      action: async () => {
        const next = await api.put<Subscription>('/billing/subscription/plan', {
          planId: plan.id,
        });
        queryClient.setQueryData(['subscription'], next);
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
                  Teste grátis até <strong>{formatDate(s.trialEndsAt)}</strong>{' '}
                  (
                  {daysLeft(s.trialEndsAt) === 1
                    ? 'falta 1 dia'
                    : `faltam ${daysLeft(s.trialEndsAt)} dias`}
                  ).
                </p>
              )}
              {s.periodEnd && s.status !== 'trialing' && (
                <p>
                  Período atual: {formatDate(s.periodStart)} a{' '}
                  {formatDate(s.periodEnd)}.
                </p>
              )}
              {s.nextPlan && (
                <p className="text-muted-foreground">
                  No fim do período, a empresa passa para o plano{' '}
                  <strong>{s.nextPlan.name}</strong> (
                  {formatMoney(s.nextPlan.price)} por mês).
                </p>
              )}
              <p className="text-muted-foreground">
                O pagamento das faturas, por Pix ou cartão pelo Mercado Pago,
                aparece aqui quando a cobrança começar.
              </p>
            </CardContent>
          </Card>
          <Card>
            <CardHeader>
              <CardTitle>Uso</CardTitle>
              <CardDescription>
                Os convites pendentes contam como usuários.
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
            </CardContent>
          </Card>
        </div>
      )}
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
