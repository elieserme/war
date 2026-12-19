/**
 * Estoque > Lotes e séries (04 §6.3): finds a lot or serial number in the stock (by its code, the
 * product, the warehouse, the expiration) and shows where it is; its page is its path from the
 * purchase (the supplier) to the final customer, movement by movement, with each document.
 */
import { useMemo } from 'react';
import type { ColumnDef, HeaderContext } from '@/components/erp/data-table/table';
import { ArrowDownLeft, ArrowUpRight } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router';
import { errorMessage } from '@/api/client';
import { documentPath, expirationState, PARTNER_ROLE, type StockLot, type StockLotEvent, TRACKING, useStockLot } from '@/api/lots';
import { MOVEMENT_REASON } from '@/api/stock';
import { cn } from '@/lib/utils';
import { formatDate, formatDateTime, formatQuantity } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Switch } from '@/components/ui/switch';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { DataTableColumnHeader, DataTable } from '@/components/erp/data-table';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { useFilter, WarehouseFilter } from './balances-page';

const ALL = '__all__';

const header = (title: string) =>
  function Header({ column }: HeaderContext<StockLot, unknown>) {
    return <DataTableColumnHeader column={column} title={title} />;
  };

export function Expiration({ date }: { date: string | null | undefined }) {
  const state = expirationState(date);
  if (!date) return <span className="text-muted-foreground">—</span>;
  return (
    <span className={cn(state === 'expired' && 'font-medium text-destructive', state === 'soon' && 'text-amber-600 dark:text-amber-500')}>
      {formatDate(date)}
      {state === 'expired' && ' (vencido)'}
    </span>
  );
}

/** Where the lot is: "D01 Loja 2 · D02 1" */
function Places({ lot }: { lot: StockLot }) {
  if (!lot.balances.length) return <span className="text-muted-foreground">Fora do estoque</span>;
  return (
    <div className="flex flex-wrap gap-1">
      {lot.balances.map((balance) => (
        <Badge key={balance.warehouseId} variant="secondary" title={`${balance.storeName} · ${balance.warehouseName}`}>
          {balance.warehouseCode} · {formatQuantity(balance.quantity)}
        </Badge>
      ))}
    </div>
  );
}

export function LotsPage() {
  const navigate = useNavigate();
  const [params, setFilter] = useFilter();
  const columns = useMemo<ColumnDef<StockLot>[]>(
    () => [
      {
        id: 'code',
        header: header('Lote / série'),
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate font-mono font-medium text-foreground">{row.original.code}</div>
            {row.original.batchCode && <span>Lote {row.original.batchCode}</span>}
            <div className="text-xs text-muted-foreground">{TRACKING[row.original.kind]}</div>
          </div>
        ),
        size: 170,
      },
      {
        id: 'name',
        header: header('Produto'),
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate text-foreground">{row.original.name}</div>
            <div className="text-xs text-muted-foreground">{row.original.sku}</div>
          </div>
        ),
        size: 220,
      },
      { id: 'expirationDate', header: header('Validade'), cell: ({ row }) => <Expiration date={row.original.expirationDate} />, size: 120 },
      { id: 'quantity', header: header('Saldo'), cell: ({ row }) => <div className="text-end font-medium">{formatQuantity(row.original.quantity)}</div>, size: 80, meta: { headerClassName: 'text-end' } },
      { id: 'balances', header: header('Onde está'), cell: ({ row }) => <Places lot={row.original} />, size: 200 },
      { id: 'location', header: header('Localização'), cell: ({ row }) => <span className="text-sm text-muted-foreground">{row.original.location ?? '—'}</span>, size: 130 },
    ],
    [],
  );

  return (
    <div>
      <PageToolbar description="Localize um lote ou número de série no estoque e consulte o caminho dele, da compra ao cliente." />
      <DataTable<StockLot>
        resource="/stock/lots"
        columns={columns}
        searchPlaceholder="Lote, número de série, produto ou SKU"
        onRowClick={(row) => navigate(`/inventory/lots/${row.id}`)}
        toolbar={
          <>
            <Input aria-label="Lote de fabricação" placeholder="Lote de fabricação" className="h-8 w-44"
              value={params.get('batchCode') ?? ''} onChange={event => setFilter('batchCode', event.target.value || null)} />
            <WarehouseFilter value={params.get('warehouseId')} onChange={(value) => setFilter('warehouseId', value)} />
            <Select value={params.get('kind') ?? ALL} onValueChange={(value) => setFilter('kind', value === ALL ? null : value)}>
              <SelectTrigger size="sm" className="w-40" aria-label="Tipo">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>Lotes e séries</SelectItem>
                <SelectItem value="lot">Lotes</SelectItem>
                <SelectItem value="serial">Números de série</SelectItem>
              </SelectContent>
            </Select>
            <div className="flex items-center gap-2">
              <Label htmlFor="expires-before" className="text-sm font-normal whitespace-nowrap">
                Vence até
              </Label>
              <Input id="expires-before" type="date" className="h-8 w-36" value={params.get('expiresBefore') ?? ''} onChange={(event) => setFilter('expiresBefore', event.target.value || null)} />
            </div>
            <div className="flex items-center gap-2">
              <Switch id="in-stock" checked={params.get('inStock') === 'true'} onCheckedChange={(value) => setFilter('inStock', value ? 'true' : null)} />
              <Label htmlFor="in-stock" className="text-sm font-normal">
                Com saldo
              </Label>
            </div>
          </>
        }
      />
    </div>
  );
}

function Partner({ event }: { event: StockLotEvent }) {
  if (!event.partnerName) return null;
  const role = event.partnerRole ? PARTNER_ROLE[event.partnerRole] : 'Parceiro';
  return (
    <div className="text-sm">
      <span className="text-muted-foreground">{role}: </span>
      {event.partnerId ? (
        <Link className="text-primary hover:underline" to={`/registry/partners/${event.partnerId}`}>
          {event.partnerName}
        </Link>
      ) : (
        <span className="text-foreground">{event.partnerName}</span>
      )}
    </div>
  );
}

/** The path of the lot: each movement, oldest first, as a timeline. */
function Path({ events }: { events: StockLotEvent[] }) {
  if (!events.length) return <p className="py-6 text-center text-sm text-muted-foreground">Nenhum movimento.</p>;
  return (
    <ol className="relative space-y-5 border-s border-border ps-6">
      {events.map((event) => {
        const path = documentPath(event.sourceType, event.sourceId);
        const entry = event.direction === 'in';
        return (
          <li key={event.movementId} className="relative">
            <span className={cn('absolute -start-[33px] flex size-5 items-center justify-center rounded-full border bg-background', entry ? 'border-green-600 text-green-600' : 'border-red-600 text-red-600')}>
              {entry ? <ArrowDownLeft className="size-3" /> : <ArrowUpRight className="size-3" />}
            </span>
            <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
              <span className="font-medium text-foreground">{MOVEMENT_REASON[event.reason] ?? event.reason}</span>
              <span className={cn('text-sm font-medium', entry ? 'text-green-600' : 'text-red-600')}>
                {entry ? '+' : '−'}
                {formatQuantity(event.quantity)}
              </span>
              <span className="text-xs text-muted-foreground">{formatDateTime(event.occurredAt)}</span>
            </div>
            <div className="text-sm text-muted-foreground">
              {event.storeName} · {event.warehouseName} ({event.warehouseCode})
              {event.documentCode &&
                (path ? (
                  <>
                    {' · '}
                    <Link className="text-primary hover:underline" to={path}>
                      {event.documentCode}
                    </Link>
                  </>
                ) : (
                  ` · ${event.documentCode}`
                ))}
            </div>
            <Partner event={event} />
            {event.notes && <div className="text-xs text-muted-foreground">{event.notes}</div>}
          </li>
        );
      })}
    </ol>
  );
}

export function LotPage() {
  const { id } = useParams();
  const query = useStockLot(id);
  if (query.isLoading) return <Skeleton className="h-96" />;
  const trace = query.data;
  if (!trace) return <div>{query.error && <FormAlert message={errorMessage(query.error)} />}</div>;
  const { lot, events } = trace;
  const supplier = events.find((event) => event.partnerRole === 'supplier');
  const customers = events.filter((event) => event.partnerRole === 'customer' && event.direction === 'out');
  const lastCustomer = customers.at(-1);
  return (
    <div>
      <PageToolbar
        title={
          <span className="flex items-center gap-3">
            <span className="font-mono">{lot.code}</span> {lot.batchCode && <Badge variant="secondary">Lote {lot.batchCode}</Badge>} <Badge variant="secondary">{TRACKING[lot.kind]}</Badge>
          </span>
        }
        description={
          <Link className="hover:underline" to={`/registry/products/${lot.productId}`}>
            {lot.name} · {lot.sku}
          </Link>
        }
      />
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_340px]">
        <Card className="min-w-0">
          <CardHeader>
            <CardTitle>Caminho</CardTitle>
          </CardHeader>
          <CardContent>
            <Path events={events} />
          </CardContent>
        </Card>
        <div className="space-y-5">
          <Card>
            <CardContent className="space-y-2 pt-5 text-sm">
              <div className="flex justify-between gap-3">
                <span className="text-muted-foreground">Saldo</span>
                <span className="font-medium text-foreground">{formatQuantity(lot.quantity)}</span>
              </div>
              <div className="flex justify-between gap-3">
                <span className="text-muted-foreground">Validade</span>
                <Expiration date={lot.expirationDate} />
              </div>
              <div className="flex justify-between gap-3">
                <span className="text-muted-foreground">Fabricação</span>
                <span>{formatDate(lot.manufacturingDate)}</span>
              </div>
              {lot.location && (
                <div className="flex justify-between gap-3">
                  <span className="text-muted-foreground">Localização</span>
                  <span>{lot.location}</span>
                </div>
              )}
              <div className="flex justify-between gap-3">
                <span className="text-muted-foreground">Fornecedor</span>
                <span className="text-end">{supplier?.partnerName ?? '—'}</span>
              </div>
              <div className="flex justify-between gap-3">
                <span className="text-muted-foreground">{customers.length > 1 ? 'Último cliente' : 'Cliente'}</span>
                <span className="text-end">{lastCustomer?.partnerName ?? '—'}</span>
              </div>
            </CardContent>
          </Card>
          <Card>
            <CardHeader>
              <CardTitle>Onde está</CardTitle>
            </CardHeader>
            <CardContent>
              {lot.balances.length === 0 ? (
                <p className="text-sm text-muted-foreground">Fora do estoque.</p>
              ) : (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Depósito</TableHead>
                      <TableHead className="text-end">Qtd.</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {lot.balances.map((balance) => (
                      <TableRow key={balance.warehouseId}>
                        <TableCell>
                          <div className="text-foreground">
                            {balance.warehouseName} ({balance.warehouseCode})
                          </div>
                          <div className="text-xs text-muted-foreground">{balance.storeName}</div>
                        </TableCell>
                        <TableCell className="text-end">{formatQuantity(balance.quantity)}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
            </CardContent>
          </Card>
        </div>
      </div>
    </div>
  );
}
