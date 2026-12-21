import { useState, type ReactNode } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { reportDateTime } from '@/api/report-calendar';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { FormAlert } from '@/components/erp/form-alert';

type Plan = {
  usage?: { activeUsers: number; reservedSeats: number; stores: number };
  plan: 'essencial' | 'empresarial';
  maxUsers: number;
  maxStores: number | null;
  trialStatus: 'available' | 'active' | 'expired';
  trialDays: number;
  trialEndsAt?: string | null;
};
const path = '/billing/plan';

export function BusinessTrial({
  scope,
  children,
}: {
  scope: string;
  children: ReactNode;
}) {
  const [review, setReview] = useState(false);
  const client = useQueryClient();
  const queryKey = ['subscription-plan', scope];
  const current = useQuery({
    queryKey,
    queryFn: ({ signal }) => api.get<Plan>(path, {}, { signal }),
    retry: false,
    gcTime: 0,
    refetchInterval: (query) =>
      query.state.data?.trialStatus === 'active' ? 60000 : false,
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
          {active ? 'Empresarial em avaliação' : 'Essencial gratuito'}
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
        {plan.trialStatus === 'available' ? (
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
      </CardContent>
    </Card>
  );
}
