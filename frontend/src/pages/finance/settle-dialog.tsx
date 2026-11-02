/**
 * The settlement of an installment (POST /financial-installments/{id}/settle): the account the
 * money goes in (or out of), the method, the date and the amount (the remaining when blank),
 * with interest, fine and discount.
 */
import { useEffect, useRef, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle } from 'lucide-react';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type InstallmentView, moneyInput, settlementTotal, type TitleKind, useAccounts } from '@/api/finance';
import { fromCents, usePaymentMethods } from '@/api/sales';
import { formatDate, formatMoney, parseDecimal, today } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Dialog, DialogBody, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { FormAlert } from '@/components/erp/form-alert';

export interface Settleable {
  id: string;
  kind: TitleKind;
  label: string;
  dueDate: string;
  remaining: string;
}

export const settleableOf = (row: InstallmentView): Settleable => ({
  id: row.id,
  kind: row.kind,
  label: `${row.titleCode} · ${row.installmentNumber}/${row.installmentsCount} · ${row.description}`,
  dueDate: row.dueDate,
  remaining: row.remaining,
});

/** Invalidates what a settlement changes: installments, titles, accounts and statements. */
export function invalidateFinance(queryClient: ReturnType<typeof useQueryClient>) {
  for (const key of ['financial-installments', 'financial-titles', 'financial-accounts', 'financial-transactions', 'statement']) {
    queryClient.invalidateQueries({ queryKey: [key] });
  }
}

export function SettleDialog({ target: current, onOpenChange }: { target: Settleable | null; onOpenChange: (open: boolean) => void }) {
  // The last one stays on screen while the dialog closes
  const last = useRef(current);
  if (current) last.current = current;
  const target = last.current;
  const queryClient = useQueryClient();
  const accounts = useAccounts();
  const methods = usePaymentMethods();
  const [values, setValues] = useState({ accountId: '', paymentMethodId: '', paidAt: today(), amount: '', interest: '', fine: '', discount: '' });

  useEffect(() => {
    if (!current || !target) return;
    const account = accounts.data?.find((each) => each.kind === 'checking') ?? accounts.data?.[0];
    setValues({ accountId: account?.id ?? '', paymentMethodId: '', paidAt: today(), amount: moneyInput(target.remaining), interest: '', fine: '', discount: '' });
  }, [current, target, accounts.data]);

  const settle = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () =>
      api.post(`/financial-installments/${target!.id}/settle`, {
        accountId: values.accountId,
        paymentMethodId: values.paymentMethodId || null,
        paidAt: values.paidAt,
        amount: parseDecimal(values.amount),
        interest: parseDecimal(values.interest),
        fine: parseDecimal(values.fine),
        discount: parseDecimal(values.discount),
      }),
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
  const verb = target?.kind === 'payable' ? 'Pagar' : 'Receber';

  return (
    <Dialog open={!!current} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{verb} parcela</DialogTitle>
          <DialogDescription>
            {target?.label} · vence {formatDate(target?.dueDate)} · em aberto {formatMoney(target?.remaining)}
          </DialogDescription>
        </DialogHeader>
        <DialogBody className="grid gap-4 sm:grid-cols-2">
          <div className="space-y-2">
            <Label>Conta</Label>
            <Select value={values.accountId} onValueChange={(value) => setValues({ ...values, accountId: value })}>
              <SelectTrigger aria-label="Conta">
                <SelectValue placeholder="Escolha a conta" />
              </SelectTrigger>
              <SelectContent>
                {(accounts.data ?? []).map((account) => (
                  <SelectItem key={account.id} value={account.id}>
                    {account.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="space-y-2">
            <Label>Forma</Label>
            <Select value={values.paymentMethodId} onValueChange={(value) => setValues({ ...values, paymentMethodId: value })}>
              <SelectTrigger aria-label="Forma de pagamento">
                <SelectValue placeholder="Opcional" />
              </SelectTrigger>
              <SelectContent>
                {(methods.data ?? []).map((method) => (
                  <SelectItem key={method.id} value={method.id}>
                    {method.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="space-y-2">
            <Label htmlFor="settle-date">Data</Label>
            <Input id="settle-date" type="date" max={today()} value={values.paidAt} onChange={set('paidAt')} />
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
            <span className="text-lg font-semibold text-mono" data-testid="settle-total">
              {formatMoney(fromCents(total))}
            </span>
          </div>
          {settle.error && (
            <div className="sm:col-span-2">
              <FormAlert message={errorMessage(settle.error)} />
            </div>
          )}
        </DialogBody>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Voltar
          </Button>
          <Button disabled={!values.accountId || total <= 0 || settle.isPending} onClick={() => settle.mutate()}>
            {settle.isPending && <LoaderCircle className="animate-spin" />} {verb}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
