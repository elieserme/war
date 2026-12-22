import { applySchedule, creditIndex, offerSchedule } from '@/api/payment-plan';
import type { ScheduledDue } from '@/api/payments';
/**
 * The payment of a sale (06 §8.1): one or more methods,
 * what is left to pay, the change of the cash and the installments of the credit card. Used by
 * the PDV and by "Concluir" of an order.
 */
import { useEffect, useMemo, useState } from 'react';
import { Banknote, CreditCard, Landmark, LoaderCircle, QrCode, Receipt, Ticket, Trash2, Wallet } from '@/components/icons';
import { cents, fromCents, paymentBalance, type PaymentKind, type PaymentMethod, type SalesPayment, usePaymentMethods } from '@/api/sales';
import { decimalText, formatDate, formatMoney, parseDecimal } from '@/shared/format';
import { cn } from '@/lib/utils';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { FormAlert } from '@/components/erp/form-alert';

const ICONS: Record<PaymentKind, typeof Banknote> = {
  cash: Banknote,
  pix: QrCode,
  debit_card: CreditCard,
  credit_card: CreditCard,
  bank_slip: Receipt,
  bank_transfer: Landmark,
  store_credit: Wallet,
  voucher: Ticket,
  other: Wallet,
};

interface Row {
  key: number;
  method: PaymentMethod;
  /** Typed in pt-BR. */
  amount: string;
  received: string;
  installments: number;
}

/** The rows of the dialog as the payments of the API. */
export function rowsToPayments(rows: Pick<Row, 'method' | 'amount' | 'received' | 'installments'>[]): SalesPayment[] {
  return rows.map((row) => {
    const amount = parseDecimal(row.amount) ?? '0';
    const received = row.method.allowsChange ? parseDecimal(row.received) : null;
    return {
      paymentMethodId: row.method.id,
      amount: fromCents(cents(amount)),
      installments: Math.max(1, row.installments),
      receivedAmount: received && cents(received) > cents(amount) ? fromCents(cents(received)) : null,
    };
  });
}

export function PaymentDialog({
  open,
  onOpenChange,
  total,
  hasCustomer,
  schedule,
  scheduleWeights,
  pos,
  pending,
  error,
  onConfirm,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** In cents. */
  total: number;
  /** A method that generates a receivable (boleto, crediário) needs the customer. */
  hasCustomer: boolean;
  schedule?: ScheduledDue[];
  scheduleWeights?: string[] | null;
  /** Only the methods of the PDV. */
  pos?: boolean;
  pending?: boolean;
  error?: string | null;
  onConfirm: (payments: SalesPayment[]) => void;
}) {
  const methods = usePaymentMethods();
  const available = useMemo(() => (methods.data ?? []).filter((method) => method.active && (!pos || method.availableInPos)), [methods.data, pos]);
  const [rows, setRows] = useState<Row[]>([]);

  const [accepted, setAccepted] = useState<string | null>(null);
  // A new payment starts empty
  useEffect(() => {
    if (open) { setRows([]); setAccepted(null); }
  }, [open]);

  const payments = rowsToPayments(rows);
  const { remaining, change } = paymentBalance(total, payments);

  const add = (method: PaymentMethod) => {
    const amount = Math.max(remaining, 0);
    setRows((list) => [...list, { key: Date.now(), method, amount: decimalText(fromCents(amount)), received: '', installments: 1 }]);
  };
  const update = (key: number, patch: Partial<Row>) => setRows((list) => list.map((row) => (row.key === key ? { ...row, ...patch } : row)));

  const index = creditIndex(rows.map((row) => row.method));
  const offered = index >= 0 && remaining === 0 ?
    offerSchedule({ schedule, scheduleWeights }, payments[index].amount, rows[index].method.maxInstallments) : null;
  const key = offered && JSON.stringify([rows.map((row) => row.key), payments, offered]);
  const applied = offered && key === accepted ? offered : null;
  const needsCustomer = rows.some((row) => row.method.generatesReceivable || ['bank_slip', 'store_credit'].includes(row.method.kind)) && !hasCustomer;
  const ready = (!accepted || !!applied) && rows.length > 0 && remaining === 0 && !needsCustomer && rows.every((row) => cents(parseDecimal(row.amount)) > 0);

  return (
    <Dialog open={open} onOpenChange={(value) => !pending && onOpenChange(value)}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>Pagamento</DialogTitle>
          <DialogDescription>Escolha as formas de pagamento até completar o total.</DialogDescription>
        </DialogHeader>
        <div className="space-y-5">
          <div className="grid grid-cols-3 gap-3 rounded-lg bg-muted/60 p-4 text-center">
            <div>
              <div className="text-xs text-muted-foreground">Total</div>
              <div className="text-lg font-semibold text-foreground">{formatMoney(fromCents(total))}</div>
            </div>
            <div>
              <div className="text-xs text-muted-foreground">Falta pagar</div>
              <div className={cn('text-lg font-semibold', remaining > 0 ? 'text-destructive' : remaining < 0 ? 'text-amber-600' : 'text-foreground')} data-testid="remaining">
                {formatMoney(fromCents(remaining))}
              </div>
            </div>
            <div>
              <div className="text-xs text-muted-foreground">Troco</div>
              <div className="text-lg font-semibold text-green-600" data-testid="change">
                {formatMoney(fromCents(change))}
              </div>
            </div>
          </div>

          <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
            {available.map((method) => {
              const Icon = ICONS[method.kind] ?? Wallet;
              return (
                <Button key={method.id} type="button" variant="outline" className="h-auto flex-col gap-1 py-3" onClick={() => add(method)} disabled={pending || remaining <= 0}>
                  <Icon className="size-5" />
                  <span className="text-xs">{method.name}</span>
                </Button>
              );
            })}
          </div>

          {rows.length > 0 && (
            <ul className="divide-y divide-border rounded-lg border border-border">
              {rows.map((row) => (
                <li key={row.key} className="flex flex-wrap items-end gap-3 p-3">
                  <div className="min-w-32 grow pb-2 text-sm font-medium text-foreground">{row.method.name}</div>
                  <div className="w-32 space-y-1">
                    <Label htmlFor={`amount-${row.key}`} className="text-xs">
                      Valor
                    </Label>
                    <Input id={`amount-${row.key}`} inputMode="decimal" value={row.amount} onChange={(event) => update(row.key, { amount: event.target.value })} aria-label={`Valor em ${row.method.name}`} />
                  </div>
                  {row.method.allowsChange && (
                    <div className="w-32 space-y-1">
                      <Label htmlFor={`received-${row.key}`} className="text-xs">
                        Recebido
                      </Label>
                      <Input
                        id={`received-${row.key}`}
                        inputMode="decimal"
                        value={row.received}
                        placeholder={row.amount}
                        autoFocus
                        onChange={(event) => update(row.key, { received: event.target.value })}
                        aria-label="Valor recebido"
                      />
                    </div>
                  )}
                  {row.method.maxInstallments > 1 && !(applied && row === rows[index]) && (
                    <div className="w-28 space-y-1">
                      <Label className="text-xs">Parcelas</Label>
                      <Select value={String(row.installments)} onValueChange={(value) => update(row.key, { installments: Number(value) })}>
                        <SelectTrigger aria-label="Parcelas">
                          <SelectValue />
                        </SelectTrigger>
                        <SelectContent>
                          {Array.from({ length: row.method.maxInstallments }, (_, index) => index + 1).map((count) => (
                            <SelectItem key={count} value={String(count)}>
                              {count}x {formatMoney(fromCents(Math.round(cents(parseDecimal(row.amount)) / count)))}
                            </SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                    </div>
                  )}
                  <Button size="icon" type="button" variant="ghost" onClick={() => setRows((list) => list.filter((item) => item.key !== row.key))} aria-label={`Remover ${row.method.name}`}>
                    <Trash2 />
                  </Button>
                </li>
              ))}
            </ul>
          )}
          {offered && <div className="rounded-md border p-3 text-sm">
            <label className="flex items-center gap-2">
              <input type="checkbox" disabled={pending} checked={!!applied} onChange={(event) => setAccepted(event.target.checked ? key : null)} />
              Aplicar condição {offered[0].name} sobre {formatMoney(payments[index].amount)} em {rows[index].method.name}
            </label>
            <div className="mt-2 max-h-32 overflow-auto">
              {offered.map((due, index) => <div key={index}>{index + 1}ª · {formatDate(due.dueDate)} · {formatMoney(due.amount)}</div>)}
            </div>
            {!applied && <p>Sem marcar, valem as parcelas da forma de pagamento.</p>}
          </div>}
          {accepted && !applied && <Button variant="outline" type="button" onClick={() => setAccepted(null)}>Parcelamento alterado. Desmarcar e revisar</Button>}
          {needsCustomer && <FormAlert message="Esta forma de pagamento gera conta a receber: informe o cliente da venda." />}
          {remaining < 0 && <FormAlert message="Os pagamentos passam do total. Para troco, use o campo Recebido do dinheiro." />}
          {error && <FormAlert message={error} />}
        </div>
        <DialogFooter>
          <Button type="button" variant="outline" onClick={() => onOpenChange(false)} disabled={pending}>
            Voltar
          </Button>
          <Button type="button" disabled={!ready || pending} onClick={() => onConfirm(applied ? applySchedule(payments, index, applied) : payments)}>
            {pending && <LoaderCircle className="animate-spin" />}
            Concluir venda
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
