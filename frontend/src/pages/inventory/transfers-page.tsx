import { PendingAction } from './pending-stock-actions';
/**
 * Estoque > Transferências (04 §11.3): goods from one warehouse to another. A draft is edited;
 * completing it moves the stock out of the origin at its average cost and into the destination.
 */
import { useEffect, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { ArrowRight, Ban, CheckCheck, LoaderCircle, Pencil, Plus, Save, Trash2 } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { saveDocument } from '@/api/save-document';
import { type StockTransfer, TRANSFER_STATUS, useProductNames, useWarehouses, warehouseLabel } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { decimalText, formatDate, formatDateTime, formatQuantity, parseDecimal } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { HistorySection } from '@/components/erp/audit-timeline';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { ProductSearch } from '@/components/erp/pickers';
import { LotsField } from '@/components/erp/lots-field';
import { type LotLine, lotLines, lotsBody, lotsSummary } from '@/api/lots';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { errorsOf } from '@/pages/purchasing/purchase-lines';

const invalidateStock = (queryClient: ReturnType<typeof useQueryClient>) => queryClient.invalidateQueries({ predicate: (query) => String(query.queryKey[0]).startsWith('stock') });

export function TransfersPage() {
  const navigate = useNavigate();
  const { can } = useAuth();
  const warehouses = useWarehouses();
  const columns = useMemo<ColumnDef<StockTransfer>[]>(
    () => [
      { id: 'number', accessorKey: 'code', header: ({ column }) => <DataTableColumnHeader column={column} title="Código" />, cell: ({ row }) => <span className="font-medium text-foreground">{row.original.code}</span>, size: 120, enableSorting: true },
      { id: 'createdAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Criada em" />, cell: ({ row }) => formatDate(row.original.createdAt), size: 110 },
      {
        id: 'route',
        header: ({ column }) => <DataTableColumnHeader column={column} title="De → para" />,
        cell: ({ row }) => (
          <span className="flex items-center gap-2">
            {warehouseLabel(warehouses.data, row.original.fromWarehouseId)} <ArrowRight className="size-3.5 text-muted-foreground" /> {warehouseLabel(warehouses.data, row.original.toWarehouseId)}
          </span>
        ),
        size: 320,
      },
      { id: 'items', header: ({ column }) => <DataTableColumnHeader column={column} title="Itens" />, cell: ({ row }) => row.original.items.length, size: 70 },
      { id: 'completedAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Concluída em" />, cell: ({ row }) => formatDateTime(row.original.completedAt), size: 150 },
      { id: 'status', accessorKey: 'status', header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />, cell: ({ row }) => <StatusBadge status={row.original.status} label={TRANSFER_STATUS[row.original.status]} />, size: 120, enableSorting: true },
    ],
    [warehouses.data],
  );
  return (
    <div>
      <PageToolbar
        actions={
          can('stock.transfer') && (
            <Button asChild>
              <Link to="/inventory/transfers/new">
                <Plus /> Nova transferência
              </Link>
            </Button>
          )
        }
      />
      <DataTable<StockTransfer> resource="/stock/transfers" columns={columns} defaultSort="-number" searchPlaceholder="Código ou observação" onRowClick={(row) => navigate(`/inventory/transfers/${row.id}`)} />
    </div>
  );
}

interface Line {
  productId: string;
  name: string;
  quantity: string;
  lots?: LotLine[];
}

function WarehouseSelect({ label, value, onChange, exclude }: { label: string; value: string; onChange: (value: string) => void; exclude?: string }) {
  const warehouses = useWarehouses();
  return (
    <div className="space-y-2">
      <Label>{label}</Label>
      <Select value={value} onValueChange={onChange}>
        <SelectTrigger aria-label={label}>
          <SelectValue placeholder="Escolha o depósito" />
        </SelectTrigger>
        <SelectContent>
          {(warehouses.data ?? [])
            .filter((warehouse) => warehouse.id !== exclude)
            .map((warehouse) => (
              <SelectItem key={warehouse.id} value={warehouse.id}>
                {warehouse.name} ({warehouse.code})
              </SelectItem>
            ))}
        </SelectContent>
      </Select>
    </div>
  );
}

export function TransferFormPage() {
  const { id } = useParams();
  const navigate = useNavigate();
  const { company } = useAuth();
  const queryClient = useQueryClient();
  const existing = useQuery({
    queryKey: ['stock/transfers', company?.id, id],
    queryFn: ({ signal }) => api.get<StockTransfer>(`/stock/transfers/${id}`, undefined, { signal }),
    enabled: !!id,
  });
  const names = useProductNames(existing.data?.items.map((item) => item.productId) ?? []);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [notes, setNotes] = useState('');
  const [lines, setLines] = useState<Line[] | null>(id ? null : []);

  useEffect(() => {
    const transfer = existing.data;
    if (!transfer || lines || !names.size) return;
    setFrom(transfer.fromWarehouseId);
    setTo(transfer.toWarehouseId);
    setNotes(transfer.notes ?? '');
    setLines(
      transfer.items.map((item) => ({ productId: item.productId, name: names.get(item.productId)?.name ?? '', quantity: decimalText(String(Number(item.quantity))), lots: lotLines(item.lots) })),
    );
  }, [existing.data, lines, names]);

  const save = useMutation({
    mutationFn: () => {
      const body = { fromWarehouseId: from, toWarehouseId: to, notes: notes.trim() || null, items: (lines ?? []).map((line) => ({ productId: line.productId, quantity: parseDecimal(line.quantity) ?? '0', lots: lotsBody(line.lots) })),
      };
      return saveDocument('/stock/transfers', id, body);
    },
    onSuccess: (saved) => {
      queryClient.invalidateQueries({ queryKey: ['stock/transfers'] });
      toast.success(id ? 'Transferência salva.' : `Transferência ${saved.code} criada.`);
      navigate(`/inventory/transfers/${saved.id}`);
    },
  });
  const errors = errorsOf(save.error);

  if (id && existing.data && existing.data.status !== 'draft') return <div><FormAlert message="Só rascunhos podem ser alterados." /></div>;
  if (!lines) return <Skeleton className="h-96" />;
  const ready = !!from && !!to && lines.length > 0 && !save.isPending;

  return (
    <div>
      <PageToolbar
        title={id ? `Editar ${existing.data?.code ?? ''}` : 'Nova transferência'}
        actions={
          <Button disabled={!ready} onClick={() => save.mutate()}>
            {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} {id ? 'Salvar' : 'Criar transferência'}
          </Button>
        }
      />
      {errors.general && (
        <div className="mb-5">
          <FormAlert message={errors.general} />
        </div>
      )}
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_320px]">
        <Card className="min-w-0">
          <CardHeader>
            <CardTitle>Produtos</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <ProductSearch
              onPick={(product) => {
                const index = lines.findIndex((line) => line.productId === product.id);
                if (index >= 0) setLines(lines.map((line, i) => (i === index ? { ...line, quantity: decimalText(String((Number(parseDecimal(line.quantity)) || 0) + 1)) } : line)));
                else setLines([...lines, { productId: product.id, name: product.name, quantity: '1' }]);
              }}
            />
            {lines.length > 0 && (
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Produto</TableHead>
                    <TableHead className="w-32 text-end">Quantidade</TableHead>
                    <TableHead className="w-10" />
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {lines.map((line, index) => (
                    <TableRow key={line.productId} aria-label={line.name}>
                      <TableCell>
                        <div className="font-medium text-foreground">{line.name}</div>
                        <LotsField
                          productId={line.productId}
                          productName={line.name}
                          quantity={line.quantity}
                          lots={line.lots}
                          onChange={(lots) => setLines(lines.map((each) => (each.productId === line.productId ? { ...each, lots } : each)))}
                          mode="out"
                          warehouseId={from || null}
                        />
                        {errors.items[index] && <div className="text-xs text-destructive">{errors.items[index]}</div>}
                      </TableCell>
                      <TableCell>
                        <Input className="h-8 text-end" inputMode="decimal" aria-label="Quantidade" value={line.quantity} onChange={(event) => setLines(lines.map((each) => (each.productId === line.productId ? { ...each, quantity: event.target.value } : each)))} />
                      </TableCell>
                      <TableCell>
                        <Button variant="ghost" size="icon-sm" aria-label={`Remover ${line.name}`} onClick={() => setLines(lines.filter((each) => each.productId !== line.productId))}>
                          <Trash2 />
                        </Button>
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
          </CardContent>
        </Card>
        <Card>
          <CardHeader>
            <CardTitle>Depósitos</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <WarehouseSelect label="Origem" value={from} onChange={setFrom} exclude={to} />
            <WarehouseSelect label="Destino" value={to} onChange={setTo} exclude={from} />
            <div className="space-y-2">
              <Label htmlFor="transfer-notes">Observação</Label>
              <Textarea id="transfer-notes" value={notes} onChange={(event) => setNotes(event.target.value)} />
            </div>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}

export function TransferPage() {
  const { id } = useParams();
  const navigate = useNavigate();
  const { can, company } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const warehouses = useWarehouses();
  const key = ['stock/transfers', company?.id, id];
  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => api.get<StockTransfer>(`/stock/transfers/${id}`, undefined, { signal }) });
  const transfer = query.data;
  const names = useProductNames(transfer?.items.map((item) => item.productId) ?? []);
  const changed = (next: StockTransfer, message: string) => {
    queryClient.setQueryData(key, next);
    invalidateStock(queryClient);
    toast.success(message);
  };
  const origin = warehouses.data?.find(w => w.id === transfer?.fromWarehouseId);
  const destination = warehouses.data?.find(w => w.id === transfer?.toWarehouseId);
  const dispatch = origin && destination && origin.storeId !== destination.storeId && transfer?.items[0]?.inTransit != null;
  const complete = useMutation({
    mutationFn: () => api.post<StockTransfer>(`/stock/transfers/${id}/${dispatch ? 'dispatch' : 'complete'}`),
    onSuccess: (next) => changed(next, dispatch ? 'Transferência expedida.' : 'Transferência concluída.'),
    onError: (error) => toast.error(errorMessage(error)),
  });

  if (query.isLoading) return <Skeleton className="h-96" />;
  if (!transfer) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;
  const draft = transfer.status === 'draft';
  const manage = can('stock.transfer');

  return (
    <div>
      <PageToolbar
        title={
          <span className="flex items-center gap-3">
            {transfer.code} <StatusBadge status={transfer.status} label={TRANSFER_STATUS[transfer.status]} />
          </span>
        }
        description={`${warehouseLabel(warehouses.data, transfer.fromWarehouseId)} → ${warehouseLabel(warehouses.data, transfer.toWarehouseId)}`}
      />
      {draft && manage && (
        <div className="mb-5 flex flex-wrap gap-2">
          <Button asChild variant="outline">
            <Link to={`/inventory/transfers/${transfer.id}/edit`}>
              <Pencil /> Editar
            </Link>
          </Button>
          <Button disabled={complete.isPending || warehouses.isLoading} onClick={() => complete.mutate()}>
            <CheckCheck /> {dispatch ? 'Expedir transferência' : 'Concluir transferência'}
          </Button>
          <Button
            variant="ghost"
            className="text-destructive"
            onClick={() =>
              confirm({
                title: `Cancelar ${transfer.code}?`,
                confirmLabel: 'Cancelar transferência',
                destructive: true,
                action: () => api.post<StockTransfer>(`/stock/transfers/${id}/cancel`).then((next) => changed(next, 'Transferência cancelada.')),
              })
            }
          >
            <Ban /> Cancelar
          </Button>
          <Button
            variant="ghost"
            className="text-destructive"
            onClick={() =>
              confirm({
                title: `Excluir ${transfer.code}?`,
                confirmLabel: 'Excluir',
                destructive: true,
                action: () =>
                  api.delete(`/stock/transfers/${id}`).then(() => {
                    queryClient.invalidateQueries({ queryKey: ['stock/transfers'] });
                    toast.success('Transferência excluída.');
                    navigate('/inventory/transfers');
                  }),
              })
            }
          >
            <Trash2 /> Excluir
          </Button>
        </div>
      )}
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_320px]">
        <Card className="min-w-0">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Produto</TableHead>
                <TableHead className="text-end">Quantidade</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {transfer.items.map((item) => (
                <TableRow key={item.id ?? item.productId}>
                  <TableCell>
                    <div className="font-medium text-foreground">{names.get(item.productId)?.name ?? '…'}</div>
                    <div className="text-xs text-muted-foreground">{names.get(item.productId)?.sku}</div>
                    {!!item.lots?.length && <div className="text-xs text-muted-foreground">Lotes/séries: {lotsSummary(item.lots)}</div>}
                  </TableCell>
                  <TableCell className="text-end">
                    {formatQuantity(item.quantity)}
                    {item.received != null && !draft && <div className="text-sm">
                      Recebido {formatQuantity(item.received)} · Em trânsito {formatQuantity(item.inTransit ?? '0')}
                      {Number(item.lost) > 0 && <p>Extravio {formatQuantity(item.lost!)}{item.lossReason && ` · ${item.lossReason}`}</p>}
                    </div>}
                    {manage && transfer.status === 'in_transit' && Number(item.inTransit) > 0 &&
                      <div className="flex flex-wrap justify-end gap-2 py-2">
                        <PendingAction<StockTransfer> line={item} operation="receive" path={'/stock/transfers/' + transfer.id}
                          done={next => changed(next, 'Recebimento registrado.')} />
                        {can('stock.adjust') && <PendingAction<StockTransfer> line={item} operation="loss"
                          path={'/stock/transfers/' + transfer.id} done={next => changed(next, 'Extravio registrado.')} />}
                      </div>}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Card>
        <Card>
          <CardContent className="space-y-2 pt-5 text-sm">
            <div className="flex justify-between gap-3">
              <span className="text-muted-foreground">Concluída em</span>
              <span>{formatDateTime(transfer.completedAt)}</span>
            </div>
            {transfer.notes && <p className="whitespace-pre-line border-t border-border pt-2">{transfer.notes}</p>}
          </CardContent>
        </Card>
      </div>
      <HistorySection className="mt-5" resource="/stock/transfers" id={transfer.id!} />
    </div>
  );
}
