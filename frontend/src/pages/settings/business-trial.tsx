import { useState, type ReactNode } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { reportDateTime } from '@/api/report-calendar';
import { formatMoney } from '@/shared/format';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { FormAlert } from '@/components/erp/form-alert';

type Cancellation = {
  revision: number;
  operationId: string;
  companyId: string;
  expectedEnd: string;
};
type Plan = {
  access?: { status: 'current' | 'grace' | 'read_only' };
  outstandingInvoice?: {
    invoiceId: string;
    total: string;
    dueAt: string;
  } | null;
  previousOperationId?: string | null;
  restoreOffer?: Cancellation | null;
  cancellationOffer?: Cancellation | null;
  accessEndsAt?: string | null;
  latestInvoice?: {
    invoiceId: string;
    startsAt: string;
    endsAt: string;
    total: string;
    paidAt?: string | null;
    refunded: string;
  };
  payerId?: string;
  monthlyPrice?: string;
  monthlyStartsAt?: string | null;
  canSubscribe?: boolean;
  usage?: { activeUsers: number; reservedSeats: number; stores: number };
  plan: 'essencial' | 'empresarial';
  maxUsers: number;
  maxStores: number | null;
  trialStatus: 'available' | 'active' | 'expired' | 'unavailable';
  trialDays: number;
  trialEndsAt?: string | null;
};
const path = '/billing/plan';

export function BusinessTrial({
  scope,
  payer,
  children,
}: {
  scope: string;
  payer?: string;
  children: ReactNode;
}) {
  const [review, setReview] = useState(false);
  const [order, setOrder] = useState<{
    operationId: string;
    companyId: string;
    previousOperationId?: string;
    expectedPrice: number;
    trialEndsAt: string | null;
  }>();
  const [cancelOffer, setCancelOffer] = useState<Cancellation>();
  const [restoreOffer, setRestoreOffer] = useState<Cancellation>();
  const client = useQueryClient();
  const queryKey = ['subscription-plan', scope];
  const current = useQuery({
    queryKey,
    queryFn: ({ signal }) => api.get<Plan>(path, {}, { signal }),
    retry: false,
    gcTime: 0,
    refetchInterval: (query) =>
      query.state.data?.access?.status === 'grace' ||
      query.state.data?.access?.status === 'read_only' ||
      query.state.data?.trialStatus === 'active' ||
      (query.state.data?.accessEndsAt &&
        query.state.data.plan === 'empresarial')
        ? 60000
        : false,
  });
  const restore = useMutation({
    mutationFn: (body: Cancellation) =>
      api.post(path + '/monthly/restore', body),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey });
      setRestoreOffer(undefined);
    },
    onError: async (error) => {
      if (error instanceof ApiError && error.status === 409) {
        setRestoreOffer(undefined);
        await client.invalidateQueries({ queryKey });
      }
    },
  });
  const cancel = useMutation({
    mutationFn: (body: Cancellation) =>
      api.post(path + '/monthly/cancel', body),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey });
      setCancelOffer(undefined);
    },
    onError: async (error) => {
      if (error instanceof ApiError && error.status === 409) {
        setCancelOffer(undefined);
        await client.invalidateQueries({ queryKey });
      }
    },
  });
  const monthly = useMutation({
    mutationFn: (body: NonNullable<typeof order>) =>
      api.post(path + '/monthly', body),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey });
      setOrder(undefined);
    },
    onError: async (error) => {
      if (error instanceof ApiError && error.status === 409) {
        setOrder(undefined);
        await client.invalidateQueries({ queryKey });
      }
    },
  });
  const start = useMutation({
    mutationFn: () => api.post<Plan>(path + '/trial', {}),
    onSuccess: async (data) => {
      await client.cancelQueries({ queryKey });
      client.setQueryData(queryKey, data);
      setReview(false);
    },
  });
  if (
    current.error instanceof ApiError &&
    [403, 404].includes(current.error.status)
  )
    return children;
  if (current.isError)
    return <FormAlert message={errorMessage(current.error)} />;
  const plan = current.data;
  if (!plan) return <Skeleton className="h-48 w-full" />;
  const active = plan.trialStatus === 'active';
  const usage = plan.usage;
  const seats = usage ? usage.activeUsers + usage.reservedSeats : 0;
  return (
    <Card>
      <CardHeader>
        <CardTitle>
          {plan.monthlyStartsAt && !active && plan.plan === 'empresarial'
            ? 'Empresarial mensal'
            : active
              ? 'Empresarial em avaliação'
              : 'Essencial gratuito'}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        <p>
          Até {plan.maxUsers} usuários ·{' '}
          {plan.maxStores == null ? 'Lojas ilimitadas' : '1 loja'} por
          assinatura
        </p>
        {usage && (
          <section
            aria-label="Consumo da assinatura"
            className="grid gap-3 sm:grid-cols-2"
          >
            <div className="space-y-1 rounded-md border p-3">
              <p className="font-medium">
                Vagas ocupadas · {seats} de {plan.maxUsers}
              </p>
              <p className="text-muted-foreground">
                Usuários ativos · {usage.activeUsers}
              </p>
              <p className="text-muted-foreground">
                Vagas reservadas · {usage.reservedSeats}
              </p>
              <p>
                {seats > plan.maxUsers
                  ? 'Acima do limite de vagas'
                  : seats === plan.maxUsers
                    ? 'Sem vagas livres'
                    : 'Vagas livres · ' + (plan.maxUsers - seats)}
              </p>
            </div>
            <div className="space-y-1 rounded-md border p-3">
              <p className="font-medium">
                Lojas cadastradas · {usage.stores}
                {plan.maxStores == null ? '' : ' de ' + plan.maxStores}
              </p>
              <p>
                {plan.maxStores == null
                  ? 'Sem limite de lojas'
                  : usage.stores > plan.maxStores
                    ? 'Acima do limite de lojas'
                    : usage.stores === plan.maxStores
                      ? 'Limite de lojas atingido'
                      : 'Há espaço para outra loja'}
              </p>
            </div>
          </section>
        )}
        {plan.accessEndsAt ? (
          <p>
            {plan.plan === 'essencial'
              ? 'O Empresarial terminou em '
              : active
                ? 'Contratação cancelada. A avaliação continua gratuita até '
                : 'Renovação cancelada. O Empresarial continua disponível até '}
            {reportDateTime(plan.accessEndsAt)} (São Paulo).{' '}
            {plan.plan === 'essencial'
              ? 'O Essencial voltou a valer.'
              : 'Depois, a assinatura volta ao Essencial sem nova cobrança.'}{' '}
            Usuários e lojas existentes permanecem disponíveis.
          </p>
        ) : plan.monthlyStartsAt ? (
          <p>
            Empresarial mensal · {formatMoney(plan.monthlyPrice ?? '499.00')}{' '}
            por mês.{' '}
            {active
              ? 'A avaliação gratuita continua até o início da cobrança em'
              : 'Início da cobrança em'}{' '}
            {reportDateTime(plan.monthlyStartsAt)} (São Paulo).
          </p>
        ) : order ? null : plan.trialStatus === 'available' ? (
          <>
            <p>
              Experimente o Empresarial por {plan.trialDays} dias com até 10
              usuários e lojas ilimitadas. A avaliação vale para todas as
              empresas da assinatura.
            </p>
            {review ? (
              <>
                <p>
                  A avaliação começa agora e só pode ser ativada uma vez. Ao
                  final, o Essencial volta automaticamente, sem cobrança.
                  Usuários e lojas existentes continuam disponíveis. Novos
                  cadastros dependem de saldo no plano.
                </p>
                <div className="flex flex-wrap gap-2">
                  <Button
                    disabled={start.isPending}
                    onClick={() => start.mutate()}
                  >
                    Confirmar início da avaliação
                  </Button>
                  <Button
                    variant="outline"
                    disabled={start.isPending}
                    onClick={() => {
                      setReview(false);
                      start.reset();
                    }}
                  >
                    Cancelar
                  </Button>
                </div>
                {start.isError && (
                  <FormAlert message={errorMessage(start.error)} />
                )}
              </>
            ) : (
              <Button onClick={() => setReview(true)}>
                Avaliar Empresarial
              </Button>
            )}
          </>
        ) : (
          <>
            <p>
              {active ? 'A avaliação termina' : 'A avaliação terminou'} em{' '}
              {reportDateTime(plan.trialEndsAt)} (São Paulo).
            </p>
            <p>
              {active
                ? 'Ao final, a assinatura volta ao Essencial sem cobrança automática.'
                : 'O Essencial voltou a valer. Usuários e lojas existentes continuam disponíveis. Novos cadastros dependem dos limites do plano.'}
            </p>
          </>
        )}
        {!review &&
          !plan.monthlyStartsAt &&
          plan.canSubscribe &&
          payer &&
          plan.payerId &&
          plan.monthlyPrice && (
            <section className="space-y-3 border-t pt-4">
              {order ? (
                <>
                  <p>Empresa pagadora · {payer}</p>
                  <p>
                    Empresarial para toda a assinatura ·{' '}
                    {formatMoney(String(order.expectedPrice))} por mês, com até
                    10 usuários e lojas ilimitadas.
                  </p>
                  <p>
                    {order.trialEndsAt
                      ? 'A avaliação permanece gratuita. A cobrança começa em ' +
                        reportDateTime(order.trialEndsAt) +
                        ' (São Paulo).'
                      : 'A cobrança começa na confirmação.'}
                  </p>
                  <div className="flex flex-wrap gap-2">
                    <Button
                      disabled={monthly.isPending}
                      onClick={() => monthly.mutate(order)}
                    >
                      Confirmar contratação mensal
                    </Button>
                    <Button
                      variant="outline"
                      disabled={monthly.isPending}
                      onClick={() => {
                        setOrder(undefined);
                        monthly.reset();
                      }}
                    >
                      Cancelar
                    </Button>
                  </div>
                </>
              ) : (
                <Button
                  variant="outline"
                  onClick={() => {
                    monthly.reset();
                    setOrder({
                      operationId: crypto.randomUUID(),
                      companyId: plan.payerId!,
                      ...(plan.previousOperationId
                        ? { previousOperationId: plan.previousOperationId }
                        : {}),
                      expectedPrice: Number(plan.monthlyPrice),
                      trialEndsAt: active ? (plan.trialEndsAt ?? null) : null,
                    });
                  }}
                >
                  Contratar Empresarial por {formatMoney(plan.monthlyPrice)}/mês
                </Button>
              )}
              {monthly.isError && (
                <FormAlert
                  message={
                    monthly.error instanceof ApiError &&
                    monthly.error.status === 409
                      ? 'Condições alteradas. Revise o plano antes de confirmar.'
                      : errorMessage(monthly.error)
                  }
                />
              )}
            </section>
          )}
        {plan.restoreOffer && payer && (
          <section className="space-y-3">
            {restoreOffer ? (
              <>
                <p>Empresa pagadora · {payer}</p>
                <p>
                  O Empresarial continuará por{' '}
                  {formatMoney(plan.monthlyPrice ?? '499.00')} por mês. Desfazer
                  o cancelamento não gera outra fatura nem altera as datas.
                </p>
                <p>
                  {active
                    ? 'A avaliação continua gratuita. A primeira cobrança começa em '
                    : 'A próxima renovação será em '}
                  {reportDateTime(restoreOffer.expectedEnd)} (São Paulo).
                </p>
                <div className="flex flex-wrap gap-2">
                  <Button
                    disabled={restore.isPending}
                    onClick={() => restore.mutate(restoreOffer)}
                  >
                    Confirmar retomada
                  </Button>
                  <Button
                    variant="outline"
                    disabled={restore.isPending}
                    onClick={() => {
                      setRestoreOffer(undefined);
                      restore.reset();
                    }}
                  >
                    Manter cancelamento
                  </Button>
                </div>
              </>
            ) : (
              <Button
                variant="outline"
                onClick={() => {
                  restore.reset();
                  setRestoreOffer(plan.restoreOffer ?? undefined);
                }}
              >
                Desfazer cancelamento
              </Button>
            )}
          </section>
        )}
        {restore.isError && (
          <FormAlert
            message={
              restore.error instanceof ApiError && restore.error.status === 409
                ? 'O prazo de retomada terminou. Revise a oferta atual antes de contratar.'
                : errorMessage(restore.error)
            }
          />
        )}
        {plan.cancellationOffer && payer && (
          <section className="space-y-3">
            {cancelOffer ? (
              <>
                <p>Empresa pagadora · {payer}</p>
                <p>
                  {cancelOffer.expectedEnd === plan.monthlyStartsAt
                    ? 'A primeira fatura não será emitida. A avaliação continua gratuita até '
                    : 'O ciclo atual continua devido. O acesso ao Empresarial termina em '}
                  {reportDateTime(cancelOffer.expectedEnd)} (São Paulo). Depois,
                  a assinatura volta ao Essencial, sem renovação.
                </p>
                <div className="flex flex-wrap gap-2">
                  <Button
                    disabled={cancel.isPending}
                    onClick={() => cancel.mutate(cancelOffer)}
                  >
                    Confirmar cancelamento
                  </Button>
                  <Button
                    variant="outline"
                    disabled={cancel.isPending}
                    onClick={() => {
                      setCancelOffer(undefined);
                      cancel.reset();
                    }}
                  >
                    Manter contratação
                  </Button>
                </div>
              </>
            ) : (
              <Button
                variant="outline"
                onClick={() => {
                  cancel.reset();
                  setCancelOffer(plan.cancellationOffer ?? undefined);
                }}
              >
                {active ? 'Cancelar contratação' : 'Cancelar renovação'}
              </Button>
            )}
            {cancel.isError && (
              <FormAlert
                message={
                  cancel.error instanceof ApiError &&
                  cancel.error.status === 409
                    ? 'O ciclo mudou. Revise a nova data antes de confirmar.'
                    : errorMessage(cancel.error)
                }
              />
            )}
          </section>
        )}
        {plan.outstandingInvoice && (
          <section className="space-y-1 border-t pt-4">
            <h3 className="font-medium">
              Mensalidade em aberto ·{' '}
              {formatMoney(plan.outstandingInvoice.total)}
            </h3>
            <p>
              Vencimento em {reportDateTime(plan.outstandingInvoice.dueAt)} (São
              Paulo)
            </p>
            <p className="break-all text-muted-foreground">
              Fatura {plan.outstandingInvoice.invoiceId}
            </p>
          </section>
        )}
        {plan.latestInvoice &&
          plan.latestInvoice.invoiceId !==
            plan.outstandingInvoice?.invoiceId && (
            <section className="space-y-1 border-t pt-4">
              <h3 className="font-medium">
                Última fatura · {formatMoney(plan.latestInvoice.total)}
              </h3>
              <p>
                Período de {reportDateTime(plan.latestInvoice.startsAt)} até{' '}
                {reportDateTime(plan.latestInvoice.endsAt)} (São Paulo)
              </p>
              <p>
                {plan.latestInvoice.paidAt
                  ? 'Pagamento confirmado em ' +
                    reportDateTime(plan.latestInvoice.paidAt)
                  : 'Aguardando pagamento'}
              </p>
              {Number(plan.latestInvoice.refunded) > 0 && (
                <p>
                  Reembolso confirmado ·{' '}
                  {formatMoney(plan.latestInvoice.refunded)}
                </p>
              )}
              <p className="break-all text-muted-foreground">
                Fatura {plan.latestInvoice.invoiceId}
              </p>
            </section>
          )}
      </CardContent>
    </Card>
  );
}
