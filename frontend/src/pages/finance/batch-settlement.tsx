import { SettlementMethod } from './settlement-method';
import { useRef, useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useAccounts } from '@/api/finance';
import { formatDate, formatMoney, today } from '@/shared/format';
import { operationId } from '@/shared/operation-id';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { invalidateFinance, type Settleable } from './settle-dialog';

export function compatible(rows: Settleable[], row: Settleable) {
  return (
    rows.length < 100 &&
    !rows.some((item) => item.id === row.id) &&
    (!rows.length ||
      (rows[0].kind === row.kind &&
        (rows[0].storeId ?? null) === (row.storeId ?? null))) &&
    /^\d+\.\d{2}$/.test(row.remaining) &&
    BigInt(row.remaining.replace('.', '')) > 0n
  );
}

export function batchTotal(rows: Settleable[]) {
  const cents = rows.reduce(
    (sum, row) => sum + BigInt(row.remaining.replace('.', '')),
    0n,
  );
  return (
    (cents / 100n).toString() + '.' + (cents % 100n).toString().padStart(2, '0')
  );
}

function request(rows: Settleable[], accountId: string, paymentDate: string, paymentMethodId: string) {
  return {
    id: operationId(),
    accountId,
    paymentDate,
    ...(paymentMethodId && { paymentMethodId }),
    items: rows.map(({ id, remaining }) => ({
      installmentId: id,
      amount: remaining,
      expectedRemaining: remaining,
    })),
  };
}

export function BatchSettlement({
  rows,
  close,
  clear,
}: {
  rows: Settleable[];
  close: () => void;
  clear: () => void;
}) {
  const client = useQueryClient();
  const accounts = useAccounts();
  const eligible = accounts.data?.filter(
    (a) =>
      a.active !== false && (a.storeId ?? null) === (rows[0].storeId ?? null),
  );
  const [paymentMethodId, setPaymentMethodId] = useState('');
  const [accountId, setAccountId] = useState('');
  const [paymentDate, setPaymentDate] = useState(today());
  const [pending, setPending] = useState<ReturnType<typeof request> | null>(
    null,
  );
  const busy = useRef(false);
  const verb = rows[0].kind === 'payable' ? 'Pagar' : 'Receber';
  const mutation = useMutation({
    retry: false,
    mutationFn: (body: ReturnType<typeof request>) =>
      api.post('/financial-installments/settle-batch', body),
    onSuccess: () => {
      toast.success('Baixa registrada para ' + rows.length + ' parcelas.');
      clear();
    },
    onError: (error) => {
      if (
        error instanceof ApiError &&
        error.status >= 400 &&
        error.status < 500 &&
        error.status !== 408
      ) {
        setPending(null);
        if (
          ['installment_changed', 'invalid_status'].includes(
            error.problem.code ?? '',
          )
        ) {
          toast.error(
            'Uma parcela mudou. Confira os saldos e selecione novamente.',
          );
          clear();
        }
      }
    },
    onSettled: () => {
      busy.current = false;
      invalidateFinance(client);
    },
  });
  const dismiss = () => {
    if (!busy.current) (pending ? clear : close)();
  };
  const valid =
    eligible?.some((a) => a.id === accountId) &&
    paymentDate &&
    paymentDate <= today();
  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open) dismiss();
      }}
    >
      <DialogContent className="max-h-[90dvh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>
            {verb} {rows.length} parcelas
          </DialogTitle>
          <DialogDescription>
            Confira todas as parcelas selecionadas, inclusive em outras páginas.
            A baixa usa o saldo integral de cada uma, sem ajustes.
          </DialogDescription>
        </DialogHeader>
        <ul className="max-h-56 overflow-auto divide-y">
          {rows.map((row) => (
            <li
              key={row.id}
              className="flex justify-between gap-3 py-2 text-sm"
            >
              <span>
                {row.label}
                <br />
                Vence em {formatDate(row.dueDate)}
              </span>
              <strong className="whitespace-nowrap">
                {formatMoney(row.remaining)}
              </strong>
            </li>
          ))}
        </ul>
        <Label htmlFor="batch-account">Conta</Label>
        <select
          id="batch-account"
          className="h-10 w-full rounded-md border bg-background px-2"
          disabled={!!pending}
          value={accountId}
          onChange={(event) => { setAccountId(event.target.value); setPaymentMethodId(''); }}
        >
          <option value="">Escolha a conta</option>
          {eligible?.map((account) => (
            <option key={account.id} value={account.id}>
              {account.name}
            </option>
          ))}
        </select>
        {accounts.error ? (
          <p role="alert">{errorMessage(accounts.error)}</p>
        ) : (
          eligible?.length === 0 && (
            <p>Nenhuma conta ativa disponível para essas parcelas.</p>
          )
        )}
        <SettlementMethod accountId={accountId} value={paymentMethodId} disabled={!!pending} change={setPaymentMethodId} />
        <Label htmlFor="batch-date">Data da baixa</Label>
        <Input
          id="batch-date"
          type="date"
          max={today()}
          disabled={!!pending}
          value={paymentDate}
          onChange={(event) => setPaymentDate(event.target.value)}
        />
        {mutation.error && (
          <p role="alert">
            {pending
              ? 'Resposta incerta. Repita o mesmo lote ou confira o extrato antes de criar outro. Operação ' +
                pending.id
              : errorMessage(mutation.error)}
          </p>
        )}
        <DialogFooter>
          <Button
            variant="outline"
            disabled={mutation.isPending}
            onClick={dismiss}
          >
            {pending && !mutation.isPending
              ? 'Fechar e conferir extrato'
              : 'Voltar'}
          </Button>
          <Button
            disabled={mutation.isPending || (!pending && !valid)}
            onClick={() => {
              if (busy.current) return;
              const body = pending ?? request(rows, accountId, paymentDate, paymentMethodId);
              busy.current = true;
              setPending(body);
              mutation.mutate(body);
            }}
          >
            {mutation.isPending
              ? 'Registrando…'
              : pending
                ? 'Repetir lote'
                : verb + ' ' + formatMoney(batchTotal(rows))}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
