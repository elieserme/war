import { SettlementMethod } from './settlement-method';
import { operationId } from '@/shared/operation-id';
import { useEffect, useRef, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle } from '@/components/icons';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import { type InstallmentView, moneyInput, settlementTotal, type TitleKind, useAccounts } from '@/api/finance';
import { fromCents } from '@/api/sales';
import { formatDate, formatMoney, parseDecimal, today } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { FormAlert } from '@/components/erp/form-alert';

export interface Settleable {
  storeId?: string | null;
  id: string;
  kind: TitleKind;
  label: string;
  dueDate: string;
  remaining: string;
}

export const settleableOf = (row: InstallmentView): Settleable => ({
  id: row.id,
  storeId: row.storeId,
  kind: row.kind,
  label: `${row.titleCode} · ${row.installmentNumber}/${row.installmentsCount} · ${row.description}`,
  dueDate: row.dueDate,
  remaining: row.remaining,
});

/** Invalidates what a settlement changes: installments, titles, accounts, statements, the cash session and the dashboard. */
export function invalidateFinance(queryClient: ReturnType<typeof useQueryClient>) {
  invalidateAfter(queryClient, 'settlement');
}

export function settlementBody(values: {
  accountId: string; paymentMethodId?: string; paymentDate: string; amount: string; interest: string; fine: string; discount: string;
}, expectedRemaining: string, id: string) {
  const money = (text: string) => {
    if (!text.trim()) return '0';
    if (!/^(?:\d+(?:[.,]\d{1,2})?|\d{1,3}(?:\.\d{3})+,\d{1,2})$/.test(text.trim())) return null;
    return parseDecimal(text);
  };
  const { accountId, paymentDate } = values;
  const amount = money(values.amount);
  const interest = money(values.interest);
  const fine = money(values.fine);
  const discount = money(values.discount);
  if (!accountId || !paymentDate || paymentDate > today() || !amount || !interest || !fine || !discount ||
      Number(amount) <= 0 || Number(amount) > Number(expectedRemaining) || Number(discount) > Number(amount) ||
      settlementTotal(values) <= 0) return null;
  return { id, accountId, ...(values.paymentMethodId && { paymentMethodId: values.paymentMethodId }), paymentDate, amount, interest, fine, discount, expectedRemaining };
}

export function SettleDialog({ target: current, onOpenChange }: { target: Settleable | null; onOpenChange: (open: boolean) => void }) {
  // The last one stays on screen while the dialog closes
  const last = useRef(current);
  if (current) last.current = current;
  const target = last.current;
  const queryClient = useQueryClient();
  const accounts = useAccounts();
  const eligible = accounts.data?.filter((account) => account.active !== false && (account.storeId ?? null) === (target?.storeId ?? null));

  const [values, setValues] = useState({ accountId: '', paymentMethodId: '', paymentDate: today(), amount: '', interest: '', fine: '', discount: '' });

  const [pending, setPending] = useState<ReturnType<typeof settlementBody>>(null);
  const initialized = useRef<string | null>(null);
  useEffect(() => {
    if (!current) {
      initialized.current = null;
      setPending(null);
      return;
    }
    if (!accounts.data || initialized.current === current.id) return;
    initialized.current = current.id;
    const account = eligible?.find((each) => each.kind === 'checking') ?? eligible?.[0];
    setValues({ accountId: account?.id ?? '', paymentMethodId: '', paymentDate: today(), amount: moneyInput(current.remaining), interest: '', fine: '', discount: '' });
  }, [current, accounts.data, eligible]);

  const settle = useMutation({
    retry: false,
    onError: (error) => {
      invalidateFinance(queryClient);
      if (error instanceof ApiError && error.status >= 400 && error.status < 500 && error.status !== 408) {
        setPending(null);
        if (error.problem.code === 'installment_changed' || error.problem.code === 'invalid_status') {
          toast.error('A parcela mudou. Confira o saldo atualizado antes de continuar.');
          onOpenChange(false);
        }
      }
    },
    mutationFn: (body: NonNullable<ReturnType<typeof settlementBody>>) =>
      api.post(`/financial-installments/${target!.id}/settle`, body),
    onSuccess: () => {
      invalidateFinance(queryClient);
      toast.success(target?.kind === 'payable' ? 'Pagamento registrado.' : 'Recebimento registrado.');
      onOpenChange(false);
    },
  });
  useEffect(() => {
    if (!current) settle.reset();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [current]);

  const set = (key: keyof typeof values) => (event: React.ChangeEvent<HTMLInputElement>) => setValues({ ...values, [key]: event.target.value });
  const total = settlementTotal(values);
  const body = target && settlementBody(values, target.remaining, pending?.id ?? '');
  const verb = target?.kind === 'payable' ? 'Pagar' : 'Receber';

  return (
    <Dialog open={!!current} onOpenChange={(open) => { if (!settle.isPending) onOpenChange(open); }}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{verb} parcela</DialogTitle>
          <DialogDescription>
            {target?.label} · vence {formatDate(target?.dueDate)} · em aberto {formatMoney(target?.remaining)}
          </DialogDescription>
        </DialogHeader>
        <fieldset disabled={!!pending} className="grid gap-4 sm:grid-cols-2">
          <div className="space-y-2">
            <Label>Conta</Label>
            <Select disabled={!!pending} value={values.accountId} onValueChange={(value) => setValues({ ...values, accountId: value, paymentMethodId: '' })}>
              <SelectTrigger aria-label="Conta">
                <SelectValue placeholder="Escolha a conta" />
              </SelectTrigger>
              <SelectContent>
                {(eligible ?? []).map((account) => (
                  <SelectItem key={account.id} value={account.id}>
                    {account.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            {eligible?.length === 0 && <p>Nenhuma conta ativa disponível para este título.</p>}
          </div>
          <div className="space-y-2">
            <SettlementMethod accountId={values.accountId} value={values.paymentMethodId} disabled={!!pending} change={(paymentMethodId) => setValues({ ...values, paymentMethodId })} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="settle-date">Data</Label>
            <Input id="settle-date" type="date" max={today()} value={values.paymentDate} onChange={set('paymentDate')} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="settle-amount">Valor (R$)</Label>
            <Input id="settle-amount" inputMode="decimal" value={values.amount} onChange={set('amount')} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="settle-interest">Juros (R$)</Label>
            <Input id="settle-interest" inputMode="decimal" placeholder="0,00" value={values.interest} onChange={set('interest')} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="settle-fine">Multa (R$)</Label>
            <Input id="settle-fine" inputMode="decimal" placeholder="0,00" value={values.fine} onChange={set('fine')} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="settle-discount">Desconto (R$)</Label>
            <Input id="settle-discount" inputMode="decimal" placeholder="0,00" value={values.discount} onChange={set('discount')} />
          </div>
          <div className="flex flex-col justify-end text-end">
            <span className="text-xs text-muted-foreground">{target?.kind === 'payable' ? 'Sai da conta' : 'Entra na conta'}</span>
            <span className="text-lg font-semibold text-foreground" data-testid="settle-total">
              {formatMoney(fromCents(total))}
            </span>
          </div>
          {settle.error && (
            <div className="sm:col-span-2">
              <FormAlert message={pending ? 'Resposta incerta. Repita a mesma baixa ou confira o extrato antes de criar outra. Operação ' + pending.id : errorMessage(settle.error)} />
            </div>
          )}
        </fieldset>
        <DialogFooter>
          <Button disabled={settle.isPending} variant="outline" onClick={() => onOpenChange(false)}>
            Voltar
          </Button>
          <Button disabled={!body || settle.isPending || (!pending && !eligible?.some((account) => account.id === values.accountId))} onClick={() => {
            if (!body) return;
            const request = pending ?? { ...body, id: operationId() };
            setPending(request);
            settle.mutate(request);
          }}>
            {settle.isPending && <LoaderCircle className="animate-spin" />} {pending && !settle.isPending ? 'Repetir baixa' : verb}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
