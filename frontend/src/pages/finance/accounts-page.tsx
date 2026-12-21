import { operationId } from '@/shared/operation-id';
/**
 * Financeiro > Contas e extratos (06 §5): the accounts with their balance, a manual entry, and
 * the statement of an account (/finance/accounts/:id) by period, with the reversal of entries.
 */
import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDownLeft, ArrowUpRight, Landmark, LoaderCircle, Plus, Undo2 } from '@/components/icons';
import { Link, useParams, useSearchParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type Direction, reversibleTransaction, type Statement, type Transaction, TRANSACTION_KIND, useAccounts, useCategories } from '@/api/finance';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { FINANCIAL_ACCOUNT_KIND } from '@/shared/labels';
import { formatDate, formatMoney, parseDecimal, toNumber, today } from '@/shared/format';
import { cents, fromCents } from '@/api/sales';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { invalidateFinance } from './settle-dialog';

/** A manual entry (POST /financial-transactions): money in or out of an account, by category. */
export function EntryDialog({ open, onOpenChange, accountId }: { open: boolean; onOpenChange: (open: boolean) => void; accountId?: string }) {
  const queryClient = useQueryClient();
  const accounts = useAccounts();
  const [direction, setDirection] = useState<Direction>('debit');
  const categories = useCategories(direction === 'credit' ? 'income' : 'expense');
  const [values, setValues] = useState({ accountId: accountId ?? '', amount: '', date: today(), description: '', categoryId: '' });
  const save = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () =>
      api.post('/financial-transactions', {
        accountId: values.accountId,
        direction,
        amount: parseDecimal(values.amount),
        transactionDate: values.date,
        description: values.description.trim() || null,
        categoryId: values.categoryId || null,
      }),
    onSuccess: () => {
      invalidateFinance(queryClient);
      toast.success('Lançamento registrado.');
      onOpenChange(false);
      setValues({ ...values, amount: '', description: '', categoryId: '' });
    },
  });
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Lançamento avulso</DialogTitle>
        </DialogHeader>
        <div className="space-y-4">
          <RadioGroup value={direction} onValueChange={(value) => setDirection(value as Direction)} className="flex gap-5">
            <div className="flex items-center gap-2">
              <RadioGroupItem value="debit" id="entry-debit" />
              <Label htmlFor="entry-debit" className="font-normal">
                Saída
              </Label>
            </div>
            <div className="flex items-center gap-2">
              <RadioGroupItem value="credit" id="entry-credit" />
              <Label htmlFor="entry-credit" className="font-normal">
                Entrada
              </Label>
            </div>
          </RadioGroup>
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
          <div className="grid grid-cols-2 gap-3">
            <div className="space-y-2">
              <Label htmlFor="entry-amount">Valor (R$)</Label>
              <Input id="entry-amount" inputMode="decimal" value={values.amount} onChange={(event) => setValues({ ...values, amount: event.target.value })} />
            </div>
            <div className="space-y-2">
              <Label htmlFor="entry-date">Data</Label>
              <Input id="entry-date" type="date" max={today()} value={values.date} onChange={(event) => setValues({ ...values, date: event.target.value })} />
            </div>
          </div>
          <div className="space-y-2">
            <Label>Categoria</Label>
            <Select value={values.categoryId} onValueChange={(value) => setValues({ ...values, categoryId: value })}>
              <SelectTrigger aria-label="Categoria">
                <SelectValue placeholder="Escolha a categoria" />
              </SelectTrigger>
              <SelectContent>
                {(categories.data ?? []).map((category) => (
                  <SelectItem key={category.id} value={category.id} disabled={!category.parentId}>
                    {category.code ? `${category.code} ` : ''}
                    {category.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="space-y-2">
            <Label htmlFor="entry-description">Descrição</Label>
            <Input id="entry-description" value={values.description} onChange={(event) => setValues({ ...values, description: event.target.value })} />
          </div>
          {save.error && <FormAlert message={errorMessage(save.error)} />}
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Voltar
          </Button>
          <Button disabled={!values.accountId || !(Number(parseDecimal(values.amount)) > 0) || !values.categoryId || save.isPending} onClick={() => save.mutate()}>
            {save.isPending && <LoaderCircle className="animate-spin" />} Lançar
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

export function AccountsPage() {
  const { can } = useAuth();
  const accounts = useAccounts();
  const [entry, setEntry] = useState(false);
  // Summed in cents: floats drift after a few accounts
  const total = (accounts.data ?? []).reduce((sum, account) => sum + cents(account.currentBalance), 0);
  return (
    <div>
      <PageToolbar
        actions={
          can('financial_transactions.create') && (
            <Button onClick={() => setEntry(true)}>
              <Plus /> Lançamento avulso
            </Button>
          )
        }
      />
      {accounts.isLoading ? (
        <Skeleton className="h-40" />
      ) : (
        <>
          <div className="grid gap-5 sm:grid-cols-2 xl:grid-cols-3">
            {(accounts.data ?? []).map((account) => (
              <Link key={account.id} to={`/finance/accounts/${account.id}`} className="group">
                <Card className="h-full transition-colors group-hover:border-primary">
                  <CardContent className="flex items-start gap-4 pt-5">
                    <span className="flex size-10 shrink-0 items-center justify-center rounded-lg bg-primary/10 text-primary">
                      <Landmark className="size-5" />
                    </span>
                    <div className="min-w-0 grow">
                      <div className="truncate font-medium text-foreground">{account.name}</div>
                      <div className="text-xs text-muted-foreground">
                        {FINANCIAL_ACCOUNT_KIND[account.kind] ?? account.kind}
                        {account.bankName && ` · ${account.bankName}`}
                      </div>
                      <div className={cn('mt-3 text-xl font-semibold', toNumber(account.currentBalance) < 0 ? 'text-red-600' : 'text-foreground')}>{formatMoney(account.currentBalance)}</div>
                    </div>
                  </CardContent>
                </Card>
              </Link>
            ))}
          </div>
          <p className="mt-4 text-end text-sm text-muted-foreground">
            Saldo de todas as contas: <span className={cn('font-semibold', total < 0 ? 'text-red-600' : 'text-foreground')}>{formatMoney(fromCents(total))}</span>
          </p>
        </>
      )}
      <EntryDialog open={entry} onOpenChange={setEntry} />
    </div>
  );
}

const monthStart = () => `${today().slice(0, 8)}01`;

export function StatementPage() {
  const { id } = useParams();
  const { can, company } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const [params, setParams] = useSearchParams();
  const [entry, setEntry] = useState(false);
  const from = params.get('dateFrom') ?? monthStart();
  const to = params.get('dateTo') ?? today();
  const query = useQuery({
    queryKey: ['statement', company?.id, id, from, to],
    queryFn: ({ signal }) => api.get<Statement>(`/financial-accounts/${id}/statement`, { dateFrom: from, dateTo: to }, { signal }),
  });
  const statement = query.data;
  const setDate = (key: string, value: string) => {
    const copy = new URLSearchParams(params);
    copy.set(key, value);
    setParams(copy, { replace: true });
  };
  // Running balance: the statement brings the transactions oldest first
  const rows = useMemo(() => {
    let balance = cents(statement?.openingBalance) + cents(statement?.openingAdjustment);
    const reversed = new Set(statement?.reversedTransactionIds);
    return (statement?.transactions ?? []).map((transaction) => {
      balance += (transaction.direction === 'credit' ? 1 : -1) * cents(transaction.amount);
      return { ...transaction, reversed: reversed.has(transaction.id), running: fromCents(balance) };
    });
  }, [statement]);

  const reverse = (transaction: Transaction) => {
    const id = operationId();
    return confirm({
      title: 'Estornar o lançamento?',
      description: `${transaction.description ?? TRANSACTION_KIND[transaction.kind]} · ${formatMoney(transaction.amount)}. ${transaction.kind === 'settlement' ? 'A parcela volta a ficar em aberto.' : ''}`,
      confirmLabel: 'Estornar',
      destructive: true,
      action: () =>
        api.post(`/financial-transactions/${transaction.id}/reverse`, { id }).then(() => {
          invalidateFinance(queryClient);
          toast.success('Lançamento estornado.');
        }),
    });
  };

  return (
    <div>
      <PageToolbar
        title={statement?.name ?? 'Extrato'}
        actions={
          can('financial_transactions.create') && (
            <Button variant="outline" onClick={() => setEntry(true)}>
              <Plus /> Lançamento avulso
            </Button>
          )
        }
      />
      <div className="mb-5 flex flex-wrap items-end gap-3">
        <div className="space-y-1.5">
          <Label htmlFor="statement-from">De</Label>
          <Input id="statement-from" type="date" className="w-40" value={from} onChange={(event) => event.target.value && setDate('dateFrom', event.target.value)} />
        </div>
        <div className="space-y-1.5">
          <Label htmlFor="statement-to">Até</Label>
          <Input id="statement-to" type="date" className="w-40" value={to} onChange={(event) => event.target.value && setDate('dateTo', event.target.value)} />
        </div>
      </div>
      {query.error && <FormAlert message={errorMessage(query.error)} />}
      {statement && (
        <div className="mb-5 grid gap-3 sm:grid-cols-4">
          {(
            [
              ['Saldo inicial', fromCents(cents(statement.openingBalance) + cents(statement.openingAdjustment)), ''],
              ['Entradas', statement.credits, 'text-green-600'],
              ['Saídas', statement.debits, 'text-red-600'],
              ['Saldo final', statement.closingBalance, toNumber(statement.closingBalance) < 0 ? 'text-red-600' : ''],
            ] as const
          ).map(([label, value, tone]) => (
            <Card key={label}>
              <CardContent className="pt-4">
                <div className="text-xs text-muted-foreground">{label}</div>
                <div className={cn('text-lg font-semibold text-foreground', tone)} data-testid={`statement-${label}`}>
                  {formatMoney(value)}
                </div>
              </CardContent>
            </Card>
          ))}
        </div>
      )}
      <Card>
        {query.isLoading ? (
          <Skeleton className="m-5 h-40" />
        ) : rows.length === 0 ? (
          <CardContent className="py-10 text-center text-sm text-muted-foreground">Nenhum lançamento no período.</CardContent>
        ) : (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead className="w-28">Data</TableHead>
                <TableHead>Descrição</TableHead>
                <TableHead className="w-32 text-end">Valor</TableHead>
                <TableHead className="w-32 text-end">Saldo</TableHead>
                <TableHead className="w-12" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {rows.map((transaction) => (
                <TableRow key={transaction.id} className={cn((transaction.reversed || transaction.reversedAt) && 'opacity-60')}>
                  <TableCell>{formatDate(transaction.transactionDate)}</TableCell>
                  <TableCell>
                    <div className="flex items-center gap-1.5 font-medium text-foreground">
                      {transaction.direction === 'credit' ? <ArrowDownLeft className="size-4 shrink-0 text-green-600" /> : <ArrowUpRight className="size-4 shrink-0 text-red-600" />}
                      <span className="truncate">{transaction.description ?? TRANSACTION_KIND[transaction.kind]}</span>
                    </div>
                    <div className="text-xs text-muted-foreground">
                      {TRANSACTION_KIND[transaction.kind] ?? transaction.kind}
                      {transaction.paymentMethodName && ' · ' + transaction.paymentMethodName}
                      {(transaction.reversed || transaction.reversedAt) && ' · estornado'}
                    </div>
                  </TableCell>
                  <TableCell className={cn('text-end font-medium', transaction.direction === 'credit' ? 'text-green-600' : 'text-red-600')}>
                    {transaction.direction === 'credit' ? '+' : '−'} {formatMoney(transaction.amount)}
                  </TableCell>
                  <TableCell className="text-end">{formatMoney(transaction.running)}</TableCell>
                  <TableCell>
                    {can('financial_transactions.reverse') && !transaction.reversed && reversibleTransaction(transaction) && (
                      <Button variant="ghost" size="icon-sm" aria-label="Estornar" title="Estornar" onClick={() => reverse(transaction)}>
                        <Undo2 />
                      </Button>
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Card>
      <EntryDialog open={entry} onOpenChange={setEntry} accountId={id} />
    </div>
  );
}
