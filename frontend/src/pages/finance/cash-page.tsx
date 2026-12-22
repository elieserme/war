/**
 * Financeiro > Caixa (04 §11.6, 06 §5): the cash session of the store — open it, withdrawals
 * (sangria) and supplies (suprimento), the summary (opening + cash sales + supplies −
 * withdrawals − refunds = expected) and the closing with the amount counted; the sessions before it.
 */
import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { ArrowDownToLine, ArrowUpFromLine, Lock, LoaderCircle, Smartphone, Unlock } from '@/components/icons';
import { useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type CashSessionView, type CashSummary, type CashMovement, TRANSACTION_KIND } from '@/api/finance';
import { fromCents } from '@/api/sales';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { useStore } from '@/providers/store-provider';
import { formatDate, formatDateTime, formatMoney, parseDecimal, toNumber } from '@/shared/format';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { useUserNames } from '@/components/erp/audit-timeline';
import { FormAlert } from '@/components/erp/form-alert';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { ReportButton } from '@/pages/reports/report-button';
import { OpenCashDialog, useCurrentCash } from '@/pages/sales/cash';

const CASH_STATUS = { open: 'Aberto', closed: 'Fechado' } as const;

/** The difference of a closing in cents: counted − expected (positive = over, negative = short). */
export const closingDifference = (declared: string, expected: string) => Math.round(((Number(parseDecimal(declared)) || 0) - toNumber(expected)) * 100);

function useSummary(id: string | undefined) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['cash-sessions', company?.id, id, 'summary'],
    queryFn: ({ signal }) => api.get<CashSummary>(`/cash-sessions/${id}/summary`, undefined, { signal }),
    enabled: !!id,
  });
}

function invalidateCash(queryClient: ReturnType<typeof useQueryClient>) {
  for (const key of ['cash-sessions', 'financial-accounts', 'financial-transactions', 'statement']) queryClient.invalidateQueries({ queryKey: [key] });
}

function MoveDialog({ kind, sessionId, onOpenChange }: { kind: 'withdrawal' | 'supply' | null; sessionId: string; onOpenChange: (open: boolean) => void }) {
  const queryClient = useQueryClient();
  const [amount, setAmount] = useState('');
  const [description, setDescription] = useState('');
  const save = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () => api.post(`/cash-sessions/${sessionId}/${kind}`, { amount: parseDecimal(amount), description: description.trim() || null }),
    onSuccess: () => {
      invalidateCash(queryClient);
      toast.success(kind === 'withdrawal' ? 'Sangria registrada.' : 'Suprimento registrado.');
      setAmount('');
      setDescription('');
      onOpenChange(false);
    },
  });
  return (
    <Dialog open={!!kind} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>{kind === 'withdrawal' ? 'Sangria' : 'Suprimento'}</DialogTitle>
          <DialogDescription>{kind === 'withdrawal' ? 'Dinheiro retirado da gaveta (para o cofre ou o banco).' : 'Dinheiro colocado na gaveta (troco).'}</DialogDescription>
        </DialogHeader>
        <div className="space-y-4">
          <div className="space-y-2">
            <Label htmlFor="move-amount">Valor (R$)</Label>
            <Input id="move-amount" inputMode="decimal" autoFocus value={amount} onChange={(event) => setAmount(event.target.value)} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="move-description">Motivo</Label>
            <Input id="move-description" value={description} onChange={(event) => setDescription(event.target.value)} />
          </div>
          {save.error && <FormAlert message={errorMessage(save.error)} />}
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Voltar
          </Button>
          <Button disabled={!(Number(parseDecimal(amount)) > 0) || save.isPending} onClick={() => save.mutate()}>
            {save.isPending && <LoaderCircle className="animate-spin" />} Registrar
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

/** The devices of the operator with sales still to send (13 §3.3): the closing warns, it does not stop. */
export function PendingDevicesAlert({ devices }: { devices: CashSummary['pendingDevices'] }) {
  if (!devices.length) return null;
  const total = devices.reduce((sum, device) => sum + device.pending, 0);
  return (
    <Alert data-testid="pending-devices">
      <Smartphone />
      <AlertDescription className="space-y-1">
        <span>
          Seus aparelhos informaram {total} pendência(s) nesta empresa. Sincronize antes de fechar. Vendas enviadas depois podem exigir revisão.
        </span>
        <ul className="list-disc ps-4">
          {devices.map((device) => (
            <li key={device.id}>
              {device.name ?? 'Aparelho'} {String(device.number).padStart(3, '0')}: {device.pending} na fila, visto em {formatDateTime(device.lastSeenAt)}
            </li>
          ))}
        </ul>
      </AlertDescription>
    </Alert>
  );
}

function CloseDialog({ open, onOpenChange, session, summary }: { open: boolean; onOpenChange: (open: boolean) => void; session: CashSessionView; summary: CashSummary }) {
  const queryClient = useQueryClient();
  const expected = summary.expected;
  const [declared, setDeclared] = useState('');
  const [notes, setNotes] = useState('');
  const difference = closingDifference(declared, expected);
  const close = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () => api.post<CashSessionView>(`/cash-sessions/${session.id}/close`, { closingAmountDeclared: parseDecimal(declared), notes: notes.trim() || null }),
    onSuccess: (closed) => {
      invalidateCash(queryClient);
      const diff = toNumber(closed.difference);
      toast.success(diff === 0 ? 'Caixa fechado sem diferença.' : `Caixa fechado com ${diff > 0 ? 'sobra' : 'falta'} de ${formatMoney(Math.abs(diff))}.`);
      onOpenChange(false);
    },
  });
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>Fechar o caixa</DialogTitle>
          <DialogDescription>Conte o dinheiro da gaveta e informe o total.</DialogDescription>
        </DialogHeader>
        <div className="space-y-4">
          <PendingDevicesAlert devices={summary.pendingDevices} />
          <div className="flex justify-between text-sm">
            <span className="text-muted-foreground">Esperado em dinheiro</span>
            <span className="font-semibold text-foreground">{formatMoney(expected)}</span>
          </div>
          <div className="space-y-2">
            <Label htmlFor="close-declared">Contado (R$)</Label>
            <Input id="close-declared" inputMode="decimal" autoFocus value={declared} onChange={(event) => setDeclared(event.target.value)} />
          </div>
          {declared && (
            <div className={cn('flex justify-between text-sm font-medium', difference === 0 ? 'text-green-600' : difference > 0 ? 'text-amber-600' : 'text-red-600')} data-testid="close-difference">
              <span>{difference === 0 ? 'Sem diferença' : difference > 0 ? 'Sobra' : 'Falta'}</span>
              <span>{formatMoney(fromCents(Math.abs(difference)))}</span>
            </div>
          )}
          <div className="space-y-2">
            <Label htmlFor="close-notes">Observação</Label>
            <Textarea id="close-notes" value={notes} onChange={(event) => setNotes(event.target.value)} />
          </div>
          {close.error && <FormAlert message={errorMessage(close.error)} />}
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Voltar
          </Button>
          <Button disabled={parseDecimal(declared) === null || close.isPending} onClick={() => close.mutate()}>
            {close.isPending && <LoaderCircle className="animate-spin" />} Fechar caixa
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

function SummaryCard({ summary, session }: { summary: CashSummary | undefined; session: CashSessionView }) {
  if (!summary) return <Skeleton className="h-64" />;
  const lines: [string, string, string?][] = [
    ['Abertura', summary.openingAmount],
    ['Vendas em dinheiro', summary.cashSales, 'text-green-600'],
    ['Devoluções em dinheiro', `-${summary.refunds}`, 'text-red-600'],
    ['Suprimentos', summary.supplies, 'text-green-600'],
    ['Sangrias', `-${summary.withdrawals}`, 'text-red-600'],
  ];
  return (
    <Card>
      <CardHeader>
        <CardTitle>Dinheiro na gaveta</CardTitle>
      </CardHeader>
      <CardContent className="space-y-1.5 text-sm">
        {lines.map(([label, value, tone]) => (
          <div key={label} className="flex justify-between">
            <span className="text-muted-foreground">{label}</span>
            <span className={cn('text-foreground', tone)}>{formatMoney(value)}</span>
          </div>
        ))}
        <div className="flex justify-between border-t border-border pt-2 text-base font-semibold">
          <span>Esperado</span>
          <span data-testid="cash-expected">{formatMoney(summary.expected)}</span>
        </div>
        {session.status === 'closed' && (
          <>
            <div className="flex justify-between">
              <span className="text-muted-foreground">Contado</span>
              <span>{formatMoney(session.closingAmountDeclared)}</span>
            </div>
            <div className={cn('flex justify-between font-medium', toNumber(session.difference) === 0 ? 'text-green-600' : 'text-red-600')}>
              <span>Diferença</span>
              <span>{formatMoney(session.difference)}</span>
            </div>
          </>
        )}
        {summary.methods.length > 0 && (
          <div className="mt-3 space-y-1.5 border-t border-border pt-3">
            <div className="text-xs font-medium uppercase text-muted-foreground">Vendas por forma</div>
            {summary.methods.map((method) => (
              <div key={JSON.stringify([method.paymentMethodId, method.kind, method.name])} className="flex justify-between">
                <span className="text-muted-foreground">{method.name}</span>
                <span className="text-foreground">{formatMoney(method.amount)}</span>
              </div>
            ))}
          </div>
        )}
      </CardContent>
    </Card>
  );
}

function SessionTransactions({ sessionId }: { sessionId: string }) {
  const { company, can } = useAuth();
  const [page, setPage] = useState(0);
  const size = 100;
  const allowed = can('financial_transactions.read');
  const query = useQuery({
    enabled: allowed,
    queryKey: ['financial-transactions', company?.id, 'cash', sessionId, page],
    queryFn: ({ signal }) => api.page<CashMovement>('/financial-transactions', { cashSessionId: sessionId, size, page }, signal),
  });
  return (
    <Card className="min-w-0">
      <CardHeader>
        <CardTitle>Movimentos do caixa</CardTitle>
      </CardHeader>
      {!allowed ? <CardContent>Sem permissão para consultar os movimentos.</CardContent> : query.error ? <CardContent><FormAlert message={errorMessage(query.error)} /></CardContent> : !query.data?.rows.length ? (
        <CardContent className="py-8 text-center text-sm text-muted-foreground">{query.isLoading ? 'Carregando…' : 'Nenhum movimento.'}</CardContent>
      ) : (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Data</TableHead>
              <TableHead>Descrição</TableHead>
              <TableHead className="text-end">Valor</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {(query.data?.rows ?? []).map((transaction) => (
              <TableRow key={transaction.id}>
                <TableCell className="w-40 text-sm">{formatDate(transaction.transactionDate)}</TableCell>
                <TableCell>
                  <div className="font-medium text-foreground">{transaction.description ?? TRANSACTION_KIND[transaction.kind]}</div>
                  <div className="text-xs text-muted-foreground">{TRANSACTION_KIND[transaction.kind] ?? transaction.kind}</div>
                </TableCell>
                <TableCell className={cn('text-end font-medium', transaction.direction === 'credit' ? 'text-green-600' : 'text-red-600')}>
                  {transaction.direction === 'credit' ? '+' : '−'} {formatMoney(transaction.amount)}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      {allowed && (page > 0 || (query.data?.total ?? 0) > size) && <div className="flex items-center justify-between gap-2 px-4">
        <Button type="button" variant="outline" disabled={page === 0} onClick={() => setPage(page - 1)}>Anterior</Button>
        <span className="text-sm">Página {page + 1}</span>
        <Button type="button" variant="outline" disabled={(page + 1) * size >= (query.data?.total ?? 0)} onClick={() => setPage(page + 1)}>Próxima</Button>
      </div>}
    </Card>
  );
}

function SessionsHistory() {
  const navigate = useNavigate();
  const users = useUserNames();
  const { stores } = useStore();
  const columns = useMemo<ColumnDef<CashSessionView>[]>(
    () => [
      { id: 'openedAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Aberto em" />, cell: ({ row }) => formatDateTime(row.original.openedAt), size: 150 },
      { id: 'closedAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Fechado em" />, cell: ({ row }) => formatDateTime(row.original.closedAt), size: 150 },
      { id: 'storeId', header: ({ column }) => <DataTableColumnHeader column={column} title="Loja" />, cell: ({ row }) => stores.find((store) => store.id === row.original.storeId)?.name ?? '—', size: 140 },
      { id: 'operatorId', header: ({ column }) => <DataTableColumnHeader column={column} title="Operador" />, cell: ({ row }) => users.get(row.original.operatorId) ?? '—', size: 150 },
      { id: 'openingAmount', header: ({ column }) => <DataTableColumnHeader column={column} title="Abertura" />, cell: ({ row }) => <div className="text-end">{formatMoney(row.original.openingAmount)}</div>, size: 100, meta: { headerClassName: 'text-end' } },
      {
        id: 'difference',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Diferença" />,
        cell: ({ row }) => <div className={cn('text-end', toNumber(row.original.difference) !== 0 && 'font-medium text-red-600')}>{row.original.difference === null ? '—' : formatMoney(row.original.difference)}</div>,
        size: 100,
        meta: { headerClassName: 'text-end' },
      },
      { id: 'status', header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />, cell: ({ row }) => <StatusBadge status={row.original.status} label={CASH_STATUS[row.original.status]} />, size: 100 },
    ],
    [users, stores],
  );
  return (
    <div className="mt-5">
      <h2 className="mb-3 text-base font-semibold text-foreground">Caixas anteriores</h2>
      <DataTable<CashSessionView> resource="/cash-sessions" columns={columns} defaultSort="-openedAt" search={false} onRowClick={(row) => navigate(`/finance/cash-sessions/${row.id}`)} />
    </div>
  );
}

export function CashPage() {
  const { can } = useAuth();
  const { storeId, store, stores, setStoreId } = useStore();
  const current = useCurrentCash(storeId);
  const session = current.data as CashSessionView | null | undefined;
  const summary = useSummary(session?.id);
  const [opening, setOpening] = useState(false);
  const [move, setMove] = useState<'withdrawal' | 'supply' | null>(null);
  const [closing, setClosing] = useState(false);

  return (
    <div>
      <PageToolbar description={store ? store.name : undefined} />
      {!storeId ? (
        <Card>
          <CardContent className="flex flex-col items-center gap-3 py-10 text-center">
            <div className="font-medium text-foreground">{stores.length ? 'De qual loja é o caixa?' : 'Nenhuma loja disponível.'}</div>
            <div className="flex flex-wrap justify-center gap-2">
              {stores.map((each) => (
                <Button key={each.id} variant="outline" onClick={() => setStoreId(each.id)}>
                  {each.name}
                </Button>
              ))}
            </div>
          </CardContent>
        </Card>
      ) : current.isLoading ? (
        <Skeleton className="h-48" />
      ) : !session ? (
        <Card>
          <CardContent className="flex flex-col items-center gap-3 py-10 text-center">
            <Lock className="size-8 text-muted-foreground" />
            <div className="font-medium text-foreground">O caixa da loja está fechado</div>
            {can('cash_sessions.open') && (
              <Button onClick={() => setOpening(true)}>
                <Unlock /> Abrir caixa
              </Button>
            )}
          </CardContent>
        </Card>
      ) : (
        <>
          <div className="mb-5 flex flex-wrap items-center gap-2">
            <StatusBadge status="open" label={`Caixa aberto desde ${formatDateTime(session.openedAt)}`} />
            <div className="grow" />
            {can('cash_sessions.open') && (
              <>
                <Button variant="outline" onClick={() => setMove('supply')}>
                  <ArrowDownToLine /> Suprimento
                </Button>
                <Button variant="outline" onClick={() => setMove('withdrawal')}>
                  <ArrowUpFromLine /> Sangria
                </Button>
              </>
            )}
            {can('cash_sessions.close') && (
              <Button onClick={() => setClosing(true)} disabled={!summary.data}>
                <Lock /> Fechar caixa
              </Button>
            )}
          </div>
          <div className="grid items-start gap-5 lg:grid-cols-[1fr_340px]">
            <SessionTransactions key={session.id} sessionId={session.id} />
            <SummaryCard summary={summary.data} session={session} />
          </div>
          <MoveDialog kind={move} sessionId={session.id} onOpenChange={(open) => !open && setMove(null)} />
          {summary.data && <CloseDialog open={closing} onOpenChange={setClosing} session={session} summary={summary.data} />}
        </>
      )}
      {storeId && <OpenCashDialog open={opening} onOpenChange={setOpening} storeId={storeId} />}
      {(can('cash_sessions.read_all') || can('cash_sessions.open')) && <SessionsHistory />}
    </div>
  );
}

export function CashSessionPage() {
  const { id } = useParams();
  const { company } = useAuth();
  const users = useUserNames();
  const query = useQuery({
    queryKey: ['cash-sessions', company?.id, id],
    queryFn: ({ signal }) => api.get<CashSessionView>(`/cash-sessions/${id}`, undefined, { signal }),
  });
  const summary = useSummary(id);
  const session = query.data;
  if (query.isLoading) return <Skeleton className="h-96" />;
  if (!session) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;
  return (
    <div>
      <PageToolbar
        title={
          <span className="flex items-center gap-3">
            Caixa de {formatDateTime(session.openedAt)} <StatusBadge status={session.status} label={CASH_STATUS[session.status]} />
          </span>
        }
        description={`${users.get(session.operatorId) ?? ''}${session.closedAt ? ` · fechado em ${formatDateTime(session.closedAt)}` : ''}`}
        actions={<ReportButton report="cash-session" values={{ sessionId: session.id }} label="Imprimir fechamento" />}
      />
      {session.notes && <p className="mb-5 whitespace-pre-line text-sm text-muted-foreground">{session.notes}</p>}
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_340px]">
        <SessionTransactions key={session.id} sessionId={session.id} />
        <SummaryCard summary={summary.data} session={session} />
      </div>
    </div>
  );
}
