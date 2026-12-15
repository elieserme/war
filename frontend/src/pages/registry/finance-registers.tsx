/**
 * Cadastros > Contas financeiras e Centros de custo (06 §5): the lists of /financial-accounts and
 * /cost-centers with new, edit and delete in a dialog, and their trash.
 */
import { useCallback, useMemo, useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { Landmark, LoaderCircle, Plus, Trash, Trash2 } from '@/components/icons';
import { useForm } from 'react-hook-form';
import { Link } from 'react-router-dom';
import { toast } from 'sonner';
import { z } from 'zod';
import { api } from '@/api/client';
import { moneyInput } from '@/api/finance';
import { useAuth } from '@/auth/auth-context';
import { applyApiErrors } from '@/lib/forms';
import { useStore } from '@/providers/store-provider';
import { FINANCIAL_ACCOUNT_KIND } from '@/shared/labels';
import { formatMoney, parseDecimal, toNumber, today } from '@/shared/format';
import { cn } from '@/lib/utils';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { HistorySection } from '@/components/erp/audit-timeline';
import { Form } from '@/components/ui/form';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { DecimalField, SelectField, SwitchField, TextField } from '@/components/erp/fields';
import { FormAlert } from '@/components/erp/form-alert';
import { TrashPage } from '@/components/erp/trash-page';
import { PageToolbar } from '@/layouts/app/components/page-header';

export interface FinancialAccount {
  id: string;
  name: string;
  kind: string;
  storeId: string | null;
  bankCode: string | null;
  bankName: string | null;
  agency: string | null;
  accountNumber: string | null;
  pixKey: string | null;
  openingBalance: string | null;
  openingDate: string | null;
  currentBalance: string;
  color: string | null;
  active: boolean;
}

export interface CostCenter {
  id: string;
  code: string | null;
  name: string;
  active: boolean;
}

const BANKED = new Set(['checking', 'savings', 'investment']);

const accountSchema = z.object({
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  kind: z.string().min(1, 'Escolha o tipo.'),
  storeId: z.string(),
  bankCode: z.string().refine((value) => value === '' || /^\d{3}$/.test(value), 'Três dígitos (ex.: 341).'),
  bankName: z.string().max(255),
  agency: z.string().max(20),
  accountNumber: z.string().max(30),
  pixKey: z.string().max(255),
  openingBalance: z.string(),
  openingDate: z.string(),
  color: z.string(),
  active: z.boolean(),
});
type AccountValues = z.infer<typeof accountSchema>;

/** The body of PUT/POST /financial-accounts from the form. */
export function accountBody(values: AccountValues) {
  const text = (value: string) => value.trim() || null;
  return {
    name: values.name.trim(),
    kind: values.kind,
    storeId: values.storeId || null,
    bankCode: text(values.bankCode),
    bankName: text(values.bankName),
    agency: text(values.agency),
    accountNumber: text(values.accountNumber),
    pixKey: text(values.pixKey),
    openingBalance: parseDecimal(values.openingBalance) ?? '0',
    openingDate: values.openingDate || null,
    color: values.color || null,
    active: values.active,
  };
}

const KINDS = Object.entries(FINANCIAL_ACCOUNT_KIND).map(([value, label]) => ({ value, label }));

function AccountDialog({ account, onClose }: { account: FinancialAccount | null; onClose: () => void }) {
  const queryClient = useQueryClient();
  const { stores } = useStore();
  const [error, setError] = useState<string | null>(null);
  const form = useForm<AccountValues>({
    resolver: zodResolver(accountSchema),
    defaultValues: {
      name: account?.name ?? '',
      kind: account?.kind ?? 'checking',
      storeId: account?.storeId ?? '',
      bankCode: account?.bankCode ?? '',
      bankName: account?.bankName ?? '',
      agency: account?.agency ?? '',
      accountNumber: account?.accountNumber ?? '',
      pixKey: account?.pixKey ?? '',
      openingBalance: moneyInput(account?.openingBalance ?? '0'),
      openingDate: account?.openingDate ?? today(),
      color: account ? (account.color ?? '') : '#1b84ff',
      active: account?.active ?? true,
    },
  });
  const kind = form.watch('kind');
  const save = useMutation({
    mutationFn: (values: AccountValues) =>
      account ? api.put(`/financial-accounts/${account.id}`, { ...accountBody(values), id: account.id }) : api.post('/financial-accounts', accountBody(values)),
    onSuccess: () => {
      toast.success(account ? 'Conta atualizada.' : 'Conta criada.');
      queryClient.invalidateQueries({ queryKey: ['financial-accounts'] });
      onClose();
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-xl">
        <Form {...form}>
          <form onSubmit={form.handleSubmit((values) => (setError(null), save.mutate(values)))} noValidate>
            <DialogHeader>
              <DialogTitle>{account ? 'Editar conta' : 'Nova conta financeira'}</DialogTitle>
            </DialogHeader>
            <div className="grid gap-4 py-4 sm:grid-cols-2">
              <div className="empty:hidden sm:col-span-2">{error && <FormAlert message={error} onClose={() => setError(null)} />}</div>
              <TextField className="sm:col-span-2" control={form.control} name="name" label="Nome" autoFocus />
              <SelectField control={form.control} name="kind" label="Tipo" options={KINDS} />
              <SelectField control={form.control} name="storeId" label="Loja" empty="Da empresa (todas)" options={stores.map((store) => ({ value: store.id, label: store.name }))} />
              {BANKED.has(kind) && (
                <>
                  <TextField control={form.control} name="bankCode" label="Código do banco" inputMode="numeric" placeholder="341" />
                  <TextField control={form.control} name="bankName" label="Banco" />
                  <TextField control={form.control} name="agency" label="Agência" />
                  <TextField control={form.control} name="accountNumber" label="Conta" />
                </>
              )}
              <TextField className="sm:col-span-2" control={form.control} name="pixKey" label="Chave PIX" />
              <DecimalField control={form.control} name="openingBalance" label="Saldo inicial (R$)" description="O saldo no dia de abertura." />
              <TextField control={form.control} name="openingDate" label="Data do saldo inicial" type="date" />
              <div className="flex items-center gap-3">
                <TextField control={form.control} name="color" label="Cor" type="color" className="w-24" />
              </div>
              <SwitchField control={form.control} name="active" label="Ativa" description="Inativa não aparece para lançar." />
              {account && <HistorySection className="sm:col-span-2" resource="/financial-accounts" id={account.id} />}
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                Voltar
              </Button>
              <Button type="submit" disabled={save.isPending}>
                {save.isPending && <LoaderCircle className="animate-spin" />} Salvar
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
}

function ActiveBadge({ active }: { active: boolean }) {
  return active ? (
    <Badge variant="success">
      Ativa
    </Badge>
  ) : (
    <Badge variant="secondary">
      Inativa
    </Badge>
  );
}

/** Delete a register of a dialog-list, with the 409 of a register in use told as it is. */
function useRemove(resource: string, key: string, label: string) {
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  return useCallback(
    (id: string, name: string) =>
    confirm({
      title: `Excluir ${name}?`,
      description: `${label} vai para a lixeira e pode ser restaurada.`,
      confirmLabel: 'Excluir',
      destructive: true,
      action: async () => {
        await api.delete(`${resource}/${id}`);
        queryClient.invalidateQueries({ queryKey: [key] });
        toast.success('Excluído. Está na lixeira.');
      },
    }),
    [confirm, queryClient, resource, key, label],
  );
}

export function FinancialAccountsPage() {
  const { can } = useAuth();
  const { stores } = useStore();
  const [editing, setEditing] = useState<FinancialAccount | null | undefined>(undefined);
  const remove = useRemove('/financial-accounts', 'financial-accounts', 'A conta');
  const columns = useMemo<ColumnDef<FinancialAccount>[]>(
    () => [
      {
        id: 'name',
        accessorKey: 'name',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Conta" />,
        cell: ({ row }) => (
          <div className="flex items-center gap-2.5">
            <span className="size-2.5 shrink-0 rounded-full" style={{ background: row.original.color ?? 'var(--color-primary)' }} />
            <div className="min-w-0">
              <div className="truncate font-medium text-foreground">{row.original.name}</div>
              <div className="truncate text-xs text-muted-foreground">
                {[row.original.bankName, row.original.agency && `ag. ${row.original.agency}`, row.original.accountNumber && `c/c ${row.original.accountNumber}`].filter(Boolean).join(' · ') || '—'}
              </div>
            </div>
          </div>
        ),
        size: 280,
        enableSorting: true,
      },
      { id: 'kind', accessorKey: 'kind', header: ({ column }) => <DataTableColumnHeader column={column} title="Tipo" />, cell: ({ row }) => FINANCIAL_ACCOUNT_KIND[row.original.kind] ?? row.original.kind, size: 160, enableSorting: true },
      { id: 'store', header: ({ column }) => <DataTableColumnHeader column={column} title="Loja" />, cell: ({ row }) => stores.find((store) => store.id === row.original.storeId)?.name ?? 'Todas', size: 150 },
      {
        id: 'currentBalance',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Saldo" />,
        cell: ({ row }) => <div className={cn('text-end font-medium', toNumber(row.original.currentBalance) < 0 ? 'text-red-600' : 'text-foreground')}>{formatMoney(row.original.currentBalance)}</div>,
        size: 140,
        meta: { headerClassName: 'text-end' },
      },
      { id: 'active', header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />, cell: ({ row }) => <ActiveBadge active={row.original.active} />, size: 100 },
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) =>
          can('financial_accounts.delete') && (
            <Button
              variant="ghost"
              size="icon-sm"
              aria-label={`Excluir ${row.original.name}`}
              onClick={(event) => {
                event.stopPropagation();
                remove(row.original.id, row.original.name);
              }}
            >
              <Trash2 />
            </Button>
          ),
        size: 60,
      },
    ],
    [can, stores, remove],
  );
  return (
    <div>
      <PageToolbar
        actions={
          <>
            {can('financial_accounts.trash') && (
              <Button variant="outline" asChild>
                <Link to="/registry/financial-accounts/trash">
                  <Trash /> Lixeira
                </Link>
              </Button>
            )}
            {can('financial_accounts.create') && (
              <Button onClick={() => setEditing(null)}>
                <Plus /> Nova conta
              </Button>
            )}
          </>
        }
      />
      <DataTable<FinancialAccount>
        resource="/financial-accounts"
        columns={columns}
        defaultSort="name"
        searchPlaceholder="Nome da conta ou banco"
        onRowClick={can('financial_accounts.update') ? (row) => setEditing(row) : undefined}
      />
      <p className="mt-3 flex items-center gap-1.5 text-xs text-muted-foreground">
        <Landmark className="size-3.5" /> O saldo e o extrato de cada conta ficam em Financeiro › Contas e extratos.
      </p>
      {editing !== undefined && <AccountDialog account={editing} onClose={() => setEditing(undefined)} />}
    </div>
  );
}

const centerSchema = z.object({
  code: z.string().max(50),
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  active: z.boolean(),
});
type CenterValues = z.infer<typeof centerSchema>;

function CostCenterDialog({ center, onClose }: { center: CostCenter | null; onClose: () => void }) {
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const form = useForm<CenterValues>({
    resolver: zodResolver(centerSchema),
    defaultValues: { code: center?.code ?? '', name: center?.name ?? '', active: center?.active ?? true },
  });
  const save = useMutation({
    mutationFn: (values: CenterValues) => {
      const body = { code: values.code.trim() || null, name: values.name.trim(), active: values.active };
      return center ? api.put(`/cost-centers/${center.id}`, { ...body, id: center.id }) : api.post('/cost-centers', body);
    },
    onSuccess: () => {
      toast.success(center ? 'Centro de custo atualizado.' : 'Centro de custo criado.');
      queryClient.invalidateQueries({ queryKey: ['cost-centers'] });
      onClose();
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-md">
        <Form {...form}>
          <form onSubmit={form.handleSubmit((values) => (setError(null), save.mutate(values)))} noValidate>
            <DialogHeader>
              <DialogTitle>{center ? 'Editar centro de custo' : 'Novo centro de custo'}</DialogTitle>
            </DialogHeader>
            <div className="space-y-4 py-4">
              <FormAlert message={error} onClose={() => setError(null)} />
              <div className="grid gap-4 sm:grid-cols-3">
                <TextField control={form.control} name="code" label="Código" />
                <TextField className="sm:col-span-2" control={form.control} name="name" label="Nome" autoFocus />
              </div>
              <SwitchField control={form.control} name="active" label="Ativo" />
              {center && <HistorySection resource="/cost-centers" id={center.id} />}
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                Voltar
              </Button>
              <Button type="submit" disabled={save.isPending}>
                {save.isPending && <LoaderCircle className="animate-spin" />} Salvar
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
}

export function CostCentersPage() {
  const { can } = useAuth();
  const [editing, setEditing] = useState<CostCenter | null | undefined>(undefined);
  const remove = useRemove('/cost-centers', 'cost-centers', 'O centro de custo');
  const columns = useMemo<ColumnDef<CostCenter>[]>(
    () => [
      { id: 'code', accessorKey: 'code', header: ({ column }) => <DataTableColumnHeader column={column} title="Código" />, cell: ({ row }) => row.original.code ?? '—', size: 120, enableSorting: true },
      { id: 'name', accessorKey: 'name', header: ({ column }) => <DataTableColumnHeader column={column} title="Nome" />, cell: ({ row }) => <span className="font-medium text-foreground">{row.original.name}</span>, size: 320, enableSorting: true },
      {
        id: 'active',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />,
        cell: ({ row }) =>
          row.original.active ? (
            <Badge variant="success">
              Ativo
            </Badge>
          ) : (
            <Badge variant="secondary">
              Inativo
            </Badge>
          ),
        size: 100,
      },
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) =>
          can('cost_centers.delete') && (
            <Button
              variant="ghost"
              size="icon-sm"
              aria-label={`Excluir ${row.original.name}`}
              onClick={(event) => {
                event.stopPropagation();
                remove(row.original.id, row.original.name);
              }}
            >
              <Trash2 />
            </Button>
          ),
        size: 60,
      },
    ],
    [can, remove],
  );
  return (
    <div>
      <PageToolbar
        actions={
          <>
            {can('cost_centers.trash') && (
              <Button variant="outline" asChild>
                <Link to="/registry/cost-centers/trash">
                  <Trash /> Lixeira
                </Link>
              </Button>
            )}
            {can('cost_centers.create') && (
              <Button onClick={() => setEditing(null)}>
                <Plus /> Novo centro de custo
              </Button>
            )}
          </>
        }
      />
      <DataTable<CostCenter> resource="/cost-centers" columns={columns} defaultSort="name" searchPlaceholder="Código ou nome" onRowClick={can('cost_centers.update') ? (row) => setEditing(row) : undefined} />
      {editing !== undefined && <CostCenterDialog center={editing} onClose={() => setEditing(undefined)} />}
    </div>
  );
}

export function FinancialAccountTrashPage() {
  return (
    <TrashPage<FinancialAccount>
      resource="/financial-accounts"
      title="Lixeira de contas financeiras"
      backTo="/registry/financial-accounts"
      describe={(account) => ({ name: account.name, detail: FINANCIAL_ACCOUNT_KIND[account.kind] ?? account.kind })}
    />
  );
}

export function CostCenterTrashPage() {
  return <TrashPage<CostCenter> resource="/cost-centers" title="Lixeira de centros de custo" backTo="/registry/cost-centers" describe={(center) => ({ name: center.name, detail: center.code ?? undefined })} />;
}

