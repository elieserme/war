/**
 * Financeiro > Transferências (06 §5): money between the company's accounts (the cash to the
 * bank, for example). A transfer is not edited: it is deleted (both entries go) and made again.
 */
import { useMemo, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { ColumnDef } from '@tanstack/react-table';
import { ArrowRight, LoaderCircle, Plus, Trash2 } from 'lucide-react';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type Transfer, useAccounts } from '@/api/finance';
import { useAuth } from '@/auth/auth-context';
import { formatDate, formatMoney, parseDecimal, today } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { DataGridColumnHeader } from '@/components/ui/data-grid-column-header';
import { Dialog, DialogBody, DialogContent, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { DataTable } from '@/components/erp/data-table';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';
import { invalidateFinance } from './settle-dialog';

function TransferDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const queryClient = useQueryClient();
  const accounts = useAccounts();
  const [values, setValues] = useState({ from: '', to: '', amount: '', date: today(), description: '' });
  const save = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () =>
      api.post('/financial-transfers', { fromAccountId: values.from, toAccountId: values.to, amount: parseDecimal(values.amount), transferDate: values.date, description: values.description.trim() || null }),
    onSuccess: () => {
      invalidateFinance(queryClient);
      queryClient.invalidateQueries({ queryKey: ['financial-transfers'] });
      toast.success('Transferência registrada.');
      setValues({ ...values, amount: '', description: '' });
      onOpenChange(false);
    },
  });
  const select = (label: string, value: string, onChange: (value: string) => void, exclude: string) => (
    <div className="space-y-2">
      <Label>{label}</Label>
      <Select value={value} onValueChange={onChange}>
        <SelectTrigger aria-label={label}>
          <SelectValue placeholder="Escolha a conta" />
        </SelectTrigger>
        <SelectContent>
          {(accounts.data ?? [])
            .filter((account) => account.id !== exclude)
            .map((account) => (
              <SelectItem key={account.id} value={account.id}>
                {account.name} ({formatMoney(account.currentBalance)})
              </SelectItem>
            ))}
        </SelectContent>
      </Select>
    </div>
  );
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Nova transferência</DialogTitle>
        </DialogHeader>
        <DialogBody className="space-y-4">
          {select('De', values.from, (from) => setValues({ ...values, from }), values.to)}
          {select('Para', values.to, (to) => setValues({ ...values, to }), values.from)}
          <div className="grid grid-cols-2 gap-3">
            <div className="space-y-2">
              <Label htmlFor="transfer-amount">Valor (R$)</Label>
              <Input id="transfer-amount" inputMode="decimal" value={values.amount} onChange={(event) => setValues({ ...values, amount: event.target.value })} />
            </div>
            <div className="space-y-2">
              <Label htmlFor="transfer-date">Data</Label>
              <Input id="transfer-date" type="date" max={today()} value={values.date} onChange={(event) => setValues({ ...values, date: event.target.value })} />
            </div>
          </div>
          <div className="space-y-2">
            <Label htmlFor="transfer-description">Descrição</Label>
            <Input id="transfer-description" value={values.description} onChange={(event) => setValues({ ...values, description: event.target.value })} />
          </div>
          {save.error && <FormAlert message={errorMessage(save.error)} />}
        </DialogBody>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Voltar
          </Button>
          <Button disabled={!values.from || !values.to || !(Number(parseDecimal(values.amount)) > 0) || save.isPending} onClick={() => save.mutate()}>
            {save.isPending && <LoaderCircle className="animate-spin" />} Transferir
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

export function FinanceTransfersPage() {
  const { can } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const accounts = useAccounts();
  const [creating, setCreating] = useState(false);
  const name = (id: string) => accounts.data?.find((account) => account.id === id)?.name ?? '…';

  const columns = useMemo<ColumnDef<Transfer>[]>(
    () => [
      { id: 'transferDate', accessorKey: 'transferDate', header: ({ column }) => <DataGridColumnHeader column={column} title="Data" />, cell: ({ row }) => formatDate(row.original.transferDate), size: 110, enableSorting: true },
      {
        id: 'route',
        header: ({ column }) => <DataGridColumnHeader column={column} title="De → para" />,
        cell: ({ row }) => (
          <span className="flex items-center gap-2 font-medium text-mono">
            {name(row.original.fromAccountId)} <ArrowRight className="size-3.5 text-muted-foreground" /> {name(row.original.toAccountId)}
          </span>
        ),
        size: 320,
      },
      { id: 'description', header: ({ column }) => <DataGridColumnHeader column={column} title="Descrição" />, cell: ({ row }) => row.original.description ?? '—', size: 220 },
      { id: 'amount', accessorKey: 'amount', header: ({ column }) => <DataGridColumnHeader column={column} title="Valor" />, cell: ({ row }) => <div className="text-end font-medium text-mono">{formatMoney(row.original.amount)}</div>, size: 120, enableSorting: true, meta: { headerClassName: 'text-end' } },
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) =>
          can('financial_transfers.delete') && (
            <Button
              variant="ghost"
              mode="icon"
              size="sm"
              aria-label="Excluir"
              onClick={() =>
                confirm({
                  title: 'Excluir a transferência?',
                  description: 'Os dois lançamentos (saída e entrada) são estornados.',
                  confirmLabel: 'Excluir',
                  destructive: true,
                  action: () =>
                    api.delete(`/financial-transfers/${row.original.id}`).then(() => {
                      invalidateFinance(queryClient);
                      queryClient.invalidateQueries({ queryKey: ['financial-transfers'] });
                      toast.success('Transferência excluída.');
                    }),
                })
              }
            >
              <Trash2 />
            </Button>
          ),
        size: 50,
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [accounts.data, can, confirm, queryClient],
  );

  return (
    <div className="container pb-5">
      <PageToolbar
        actions={
          can('financial_transfers.create') && (
            <Button onClick={() => setCreating(true)}>
              <Plus /> Nova transferência
            </Button>
          )
        }
      />
      <DataTable<Transfer> resource="/financial-transfers" columns={columns} defaultSort="-transferDate" searchPlaceholder="Descrição" />
      <TransferDialog open={creating} onOpenChange={setCreating} />
    </div>
  );
}
