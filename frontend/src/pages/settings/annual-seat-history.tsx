import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { reportDateTime } from '@/api/report-calendar';
import { formatDate, formatMoney } from '@/shared/format';
import { useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { FormAlert } from '@/components/erp/form-alert';
import type { SeatQuote } from './annual-seats';

const labels = {
  paid: 'Paga',
  void: 'Cancelada',
  open: 'Em aberto',
  no_charge: 'Sem cobrança',
  refunded: 'Reembolsada',
  partially_refunded: 'Reembolso parcial',
};
type Entry = SeatQuote & {
  operationId: string;
  invoiceId: string | null;
  paidAt: string | null;
  refundedAt: string | null;
  refundedAmount: string;
  pendingRefundAmount: string | null;
  status: keyof typeof labels;
};

export function AnnualSeatHistory({ scope }: { scope: string }) {
  const [pages, setPages] = useState<string[]>([]);
  const after = pages.at(-1);
  const history = useQuery({
    queryKey: ['annual-seat-history', scope, after],
    queryFn: ({ signal }) =>
      api.get<{ items: Entry[]; next: string | null }>(
        '/billing/annual-seats/history',
        after ? { after } : {},
        { signal },
      ),
    retry: false,
    gcTime: 0,
  });
  if (
    history.error instanceof ApiError &&
    [403, 404].includes(history.error.status)
  )
    return null;
  const next = history.data?.next;
  return (
    <Card>
      <CardHeader className="flex items-center justify-between gap-2">
        <CardTitle>Histórico de vagas e faturas</CardTitle>
        <Button
          variant="outline"
          disabled={history.isFetching}
          onClick={() => (after ? setPages([]) : void history.refetch())}
        >
          Atualizar
        </Button>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        {history.isLoading && <p>Carregando contratações…</p>}
        {history.isError ? (
          <FormAlert message={errorMessage(history.error)} />
        ) : history.data?.items.length === 0 ? (
          <p>Nenhuma contratação registrada.</p>
        ) : (
          history.data?.items.map((row) => (
            <details key={row.operationId} className="border-b pb-3">
              <summary className="cursor-pointer">
                {formatDate(row.activationDate)} · {row.quantity}{' '}
                {row.quantity === 1 ? 'vaga' : 'vagas'} ·{' '}
                <strong>{formatMoney(row.total)}</strong> · {labels[row.status]}
                {row.pendingRefundAmount && (
                  <strong> · Reembolso em revisão</strong>
                )}
              </summary>
              <div className="mt-2 space-y-1 break-words text-muted-foreground">
                <p>
                  Ciclo iniciado em {formatDate(row.cycleStart)} · Renovação em{' '}
                  {formatDate(row.renewalDate)}
                </p>
                <p>
                  {formatMoney(row.annualUnitPrice)} por vaga ao ano ·{' '}
                  {row.remainingDays} de {row.cycleDays} dias
                </p>
                {row.invoiceId && <p>Fatura {row.invoiceId}</p>}
                {row.pendingRefundAmount && (
                  <p>
                    Reembolso de {formatMoney(row.pendingRefundAmount)}{' '}
                    aguardando a confirmação do pagamento correspondente. As
                    vagas permanecem inalteradas por esse aviso.
                  </p>
                )}
                {row.status === 'partially_refunded' && (
                  <p>
                    Crédito acumulado de {formatMoney(row.refundedAmount)}. O
                    reembolso parcial mantém as vagas contratadas.
                  </p>
                )}
                {row.refundedAt && (
                  <p>
                    Reembolso integral registrado em{' '}
                    {reportDateTime(row.refundedAt)} (São Paulo). Vagas
                    retiradas da assinatura.
                  </p>
                )}
                {row.paidAt && (
                  <p>
                    Pagamento aprovado em {reportDateTime(row.paidAt)} (São
                    Paulo)
                  </p>
                )}
                <p>Operação {row.operationId}</p>
              </div>
            </details>
          ))
        )}
        <div className="flex gap-2">
          {after && (
            <Button
              variant="outline"
              onClick={() => setPages(pages.slice(0, -1))}
            >
              Anterior
            </Button>
          )}
          {next && !history.isError && (
            <Button
              variant="outline"
              onClick={() => setPages([...pages, next])}
            >
              Próxima
            </Button>
          )}
        </div>
      </CardContent>
    </Card>
  );
}
