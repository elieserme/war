import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import {
  quoteReturn,
  remaining,
  type ReturnReceipt,
  type ReturnRequest,
  type SaleDetail,
} from '@/api/sale-returns';
import { formatDateTime, formatMoney } from '@/shared/format';
import { operationId } from '@/shared/operation-id';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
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
import { Textarea } from '@/components/ui/textarea';
import { FormAlert } from '@/components/erp/form-alert';

const conflicts: Record<string, string> = {
  cash_session_required: 'Abra seu caixa na loja da venda antes de devolver.',
  insufficient_cash:
    'Confira o saldo disponível no caixa e o valor da devolução.',
  settlement_required: 'A venda precisa estar concluída e paga.',
  quantity_exceeds_sale:
    'Confira o saldo de cada item antes de tentar novamente.',
  return_changed:
    'O valor da devolução mudou. Confira os dados atualizados antes de confirmar.',
  operation_conflict:
    'Essa operação já foi usada. Confira o histórico antes de prosseguir.',
  nfse_dispatch_conflict: 'Confira a situação da NFS-e antes de devolver.',
  nfe_cancellation_conflict:
    'Confira o cancelamento da NF-e antes de devolver.',
  nfce_cancellation_conflict:
    'Confira o cancelamento da NFC-e antes de devolver.',
};

export function SaleReturns({
  sale,
  mayReturn,
  scope,
}: {
  sale: SaleDetail;
  mayReturn: boolean;
  scope: string;
}) {
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState('');
  const [quantities, setQuantities] = useState<Record<string, string>>({});
  const [pending, setPending] = useState<ReturnRequest | null>(null);
  const client = useQueryClient();
  const path = '/sales-orders/' + sale.id + '/returns';
  const history = useQuery({
    enabled: open,
    queryKey: ['sales-orders', scope, sale.id, 'returns'],
    queryFn: ({ signal }) =>
      api.get<ReturnReceipt[]>(path, undefined, { signal }),
  });

  const submit = useMutation({
    retry: false,
    mutationFn: (request: ReturnRequest) =>
      api.post<ReturnReceipt>(path, request),
    onSuccess: (receipt) => {
      setPending(null);
      setOpen(false);
      setQuantities({});
      setReason('');
      invalidateAfter(client, 'sale');
      toast.success(
        'Devolução registrada no caixa. Valor de ' +
          formatMoney(receipt.amount) +
          '.',
      );
    },
    onError: (error) => {
      if (
        error instanceof ApiError &&
        error.status >= 400 &&
        error.status < 500 &&
        error.status !== 408
      ) {
        if (error.problem.code === 'return_changed') {
          setQuantities({});
          setReason('');
        }
        setPending(null);
        invalidateAfter(client, 'sale');
      } else {
        void history.refetch();
      }
    },
  });

  const lines = sale.items.filter((line) => remaining(line) !== '0.0000');
  let quote: ReturnType<typeof quoteReturn> | undefined;
  let warning: string | null = null;
  try {
    quote = quoteReturn(lines, quantities);
  } catch (error) {
    warning = (error as Error).message;
  }
  const canEdit = mayReturn && lines.length > 0 && !pending;
  const message =
    submit.error instanceof ApiError
      ? conflicts[submit.error.problem.code ?? '']
      : null;
  const amount = pending?.expectedAmount ?? quote?.expectedAmount;
  const confirm = () => {
    if (submit.isPending || !mayReturn) return;
    if (pending) return submit.mutate(pending);
    if (!reason.trim() || !quote?.items.length) return;
    const request = {
      ...quote,
      reason: reason.trim(),
      id: operationId(),
      expectedReturnedAmount: sale.returnedAmount,
    };
    setPending(request);
    submit.mutate(request);
  };

  return (
    <>
      <Button type="button" variant="outline" onClick={() => setOpen(true)}>
        {pending ? 'Conferir devolução' : 'Devoluções'}
        {Number(sale.returnedAmount) > 0 &&
          ' · ' + formatMoney(sale.returnedAmount)}
      </Button>
      <Dialog
        open={open}
        onOpenChange={(value) => !submit.isPending && setOpen(value)}
      >
        <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-xl">
          <DialogHeader>
            <DialogTitle>Devoluções da venda {sale.code}</DialogTitle>
            <DialogDescription>
              O valor sai em dinheiro do seu caixa nesta loja. Itens de estoque
              voltam ao depósito. A devolução não emite documento fiscal nem
              solicita estorno à operadora.
            </DialogDescription>
          </DialogHeader>
          {history.isLoading && <p>Consultando o histórico…</p>}
          {history.error && <FormAlert message={errorMessage(history.error)} />}
          {history.data?.map((entry) => (
            <div key={entry.id} className="rounded-md border p-3 text-sm">
              <div className="flex justify-between gap-2">
                <span>{formatDateTime(entry.createdAt)}</span>
                <strong>{formatMoney(entry.amount)}</strong>
              </div>
              <p className="break-words">{entry.reason}</p>
              {entry.items.map((item) => (
                <div className="text-muted-foreground" key={item.saleItemId}>
                  {String(item.quantity).replace('.', ',')} ×{' '}
                  {sale.items.find((line) => line.id === item.saleItemId)
                    ?.description ?? 'Item'}
                </div>
              ))}
            </div>
          ))}
          {history.data?.length === 0 && (
            <p className="text-sm text-muted-foreground">
              Nenhuma devolução registrada.
            </p>
          )}
          {canEdit && (
            <>
              <div className="space-y-3">
                {lines.map((line) => (
                  <div
                    key={line.id}
                    className="grid grid-cols-[1fr_7rem] items-center gap-3"
                  >
                    <div>
                      <Label htmlFor={'return-' + line.id}>
                        {line.description}
                      </Label>
                      <div className="text-xs text-muted-foreground">
                        Disponível {remaining(line).replace('.', ',')}
                        {line.lots.length > 0 && ' · Linha inteira'}
                      </div>
                    </div>
                    <Input
                      id={'return-' + line.id}
                      inputMode="decimal"
                      placeholder="0"
                      maxLength={24}
                      value={quantities[line.id] ?? ''}
                      onChange={(event) =>
                        setQuantities({
                          ...quantities,
                          [line.id]: event.target.value,
                        })
                      }
                    />
                  </div>
                ))}
              </div>
              <Label htmlFor="return-reason">Motivo da devolução</Label>
              <Textarea
                id="return-reason"
                value={reason}
                maxLength={255}
                onChange={(event) => setReason(event.target.value)}
              />
            </>
          )}
          {pending && !submit.isPending && (
            <p role="alert">
              Operação {pending.id}. Confira o histórico e repita a mesma
              operação para recuperar o comprovante. Verifique se o dinheiro já
              foi entregue antes de pagar.
            </p>
          )}
          {submit.error && !pending && (
            <FormAlert message={message ?? errorMessage(submit.error)} />
          )}
          {warning && !pending && <FormAlert message={warning} />}
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              disabled={submit.isPending}
              onClick={() => setOpen(false)}
            >
              Fechar
            </Button>
            {mayReturn && (canEdit || pending) && (
              <Button
                type="button"
                disabled={
                  submit.isPending ||
                  (!pending &&
                    (!reason.trim() ||
                      !quote?.items.length ||
                      !history.isSuccess ||
                      history.isFetching))
                }
                onClick={confirm}
              >
                {submit.isPending
                  ? 'Registrando…'
                  : pending
                    ? 'Repetir operação de ' + formatMoney(amount)
                    : 'Devolver ' + formatMoney(amount) + ' em dinheiro'}
              </Button>
            )}
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
}
