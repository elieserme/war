/**
 * Estoque > Ajustes (04 §11.2): a manual adjustment of a warehouse. "Ajuste" takes the counted
 * balance of each product (the API moves the difference); loss and internal use take the
 * quantity that goes out; the initial balance, the quantity that comes in.
 */
import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle, Save, Trash2 } from '@/components/icons';
import { useNavigate } from 'react-router';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { ADJUSTMENT_REASONS, type StockBalanceRow, type StockMovement, useWarehouses } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { formatQuantity, parseDecimal } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { FormAlert } from '@/components/erp/form-alert';
import { ProductSearch } from '@/components/erp/pickers';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { errorsOf } from '@/pages/purchasing/purchase-lines';
import { LotsField } from '@/components/erp/lots-field';
import { type LotLine, lotsBody } from '@/api/lots';

export interface AdjustmentLine {
  productId: string;
  name: string;
  value: string;
  /** Of a product tracked by lot or serial: the lots that come in or go out */
  lots?: LotLine[];
}

/** The body of POST /stock/adjustments: "Ajuste" sends the counted balance (newQuantity). */
export function adjustmentBody(warehouseId: string, reason: string, lines: AdjustmentLine[], notes: string) {
  const counted = reason === 'adjustment';
  return {
    warehouseId,
    reason,
    items: lines.map((line) => ({
      productId: line.productId,
      ...(counted ? { newQuantity: parseDecimal(line.value) } : { quantity: parseDecimal(line.value) }),
      notes: notes.trim() || null,
      ...(line.lots?.length ? { lots: lotsBody(line.lots) } : {}),
    })),
  };
}

function useBalance(productId: string, warehouseId: string) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['stock/balances', company?.id, 'one', productId, warehouseId],
    queryFn: ({ signal }) => api.get<StockBalanceRow[]>('/stock/balances', { productId, warehouseId, size: 1 }, { signal }),
    enabled: !!warehouseId,
  });
}

function Balance({ productId, warehouseId }: { productId: string; warehouseId: string }) {
  const query = useBalance(productId, warehouseId);
  if (!warehouseId) return <>—</>;
  return <>{query.data ? formatQuantity(query.data[0]?.quantity ?? 0) : '…'}</>;
}

/** The lots of a line: what comes in or goes out (for "Ajuste", the difference to the balance). */
function LineLots({ line, warehouseId, reason, onChange }: { line: AdjustmentLine; warehouseId: string; reason: string; onChange: (lots: LotLine[]) => void }) {
  const balance = useBalance(line.productId, warehouseId);
  const typed = Number(parseDecimal(line.value) ?? 0) || 0;
  let mode: 'in' | 'out' = reason === 'initial' ? 'in' : 'out';
  let quantity = typed;
  if (reason === 'adjustment') {
    const current = Number(balance.data?.[0]?.quantity ?? 0) || 0;
    mode = typed >= current ? 'in' : 'out';
    quantity = Math.abs(Number((typed - current).toPrecision(15)));
  }
  return (
    <LotsField
      productId={line.productId}
      productName={line.name}
      quantity={String(quantity).replace('.', ',')}
      lots={line.lots}
      onChange={onChange}
      mode={mode}
      warehouseId={warehouseId || null}
      disabled={!warehouseId}
    />
  );
}

export function AdjustmentPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const warehouses = useWarehouses();
  const [warehouseId, setWarehouseId] = useState('');
  const [reason, setReason] = useState('adjustment');
  const [lines, setLines] = useState<AdjustmentLine[]>([]);
  const [notes, setNotes] = useState('');
  const counted = reason === 'adjustment';

  const save = useMutation({
    mutationFn: () => api.post<{ id: string; movements: StockMovement[] }>('/stock/adjustments', adjustmentBody(warehouseId, reason, lines, notes)),
    onSuccess: (result) => {
      queryClient.invalidateQueries({ predicate: (query) => String(query.queryKey[0]).startsWith('stock') });
      const moved = result.movements?.length ?? 0;
      toast.success(moved ? `Ajuste lançado: ${moved} movimentaç${moved === 1 ? 'ão' : 'ões'}.` : 'Nada a ajustar: os saldos já eram esses.');
      navigate('/inventory/movements');
    },
  });
  const errors = errorsOf(save.error);
  const ready = !!warehouseId && lines.length > 0 && lines.every((line) => parseDecimal(line.value) !== null) && !save.isPending;

  return (
    <div>
      <PageToolbar
        actions={
          <Button disabled={!ready} onClick={() => save.mutate()}>
            {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} Lançar ajuste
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
                if (!product.controlsStock || product.kind === 'service') {
                  toast.error(`${product.name} não controla estoque.`);
                  return;
                }
                if (!lines.some((line) => line.productId === product.id)) setLines([...lines, { productId: product.id, name: product.name, value: '' }]);
              }}
            />
            {lines.length > 0 && (
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Produto</TableHead>
                    <TableHead className="w-28 text-end">Saldo atual</TableHead>
                    <TableHead className="w-36 text-end">{counted ? 'Saldo contado' : 'Quantidade'}</TableHead>
                    <TableHead className="w-10" />
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {lines.map((line, index) => (
                    <TableRow key={line.productId} aria-label={line.name}>
                      <TableCell>
                        <div className="font-medium text-foreground">{line.name}</div>
                        <LineLots
                          line={line}
                          warehouseId={warehouseId}
                          reason={reason}
                          onChange={(lots) => setLines(lines.map((each) => (each.productId === line.productId ? { ...each, lots } : each)))}
                        />
                        {errors.items[index] && <div className="text-xs text-destructive">{errors.items[index]}</div>}
                      </TableCell>
                      <TableCell className="text-end text-muted-foreground">
                        <Balance productId={line.productId} warehouseId={warehouseId} />
                      </TableCell>
                      <TableCell>
                        <Input
                          className="h-8 text-end"
                          inputMode="decimal"
                          aria-label={counted ? 'Saldo contado' : 'Quantidade'}
                          value={line.value}
                          onChange={(event) => setLines(lines.map((each) => (each.productId === line.productId ? { ...each, value: event.target.value } : each)))}
                        />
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
            <CardTitle>Ajuste</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="space-y-2">
              <Label>Depósito</Label>
              <Select value={warehouseId} onValueChange={setWarehouseId}>
                <SelectTrigger aria-label="Depósito">
                  <SelectValue placeholder="Escolha o depósito" />
                </SelectTrigger>
                <SelectContent>
                  {(warehouses.data ?? []).map((warehouse) => (
                    <SelectItem key={warehouse.id} value={warehouse.id}>
                      {warehouse.name} ({warehouse.code})
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-2">
              <Label>Motivo</Label>
              <RadioGroup value={reason} onValueChange={setReason} className="gap-2.5">
                {ADJUSTMENT_REASONS.map((item) => (
                  <div key={item.value} className="flex items-center gap-2">
                    <RadioGroupItem value={item.value} id={`reason-${item.value}`} />
                    <Label htmlFor={`reason-${item.value}`} className="font-normal">
                      {item.label}
                      <span className="ms-1 text-xs text-muted-foreground">{item.direction === null ? '(informe o saldo contado)' : item.direction === 'out' ? '(saída)' : '(entrada)'}</span>
                    </Label>
                  </div>
                ))}
              </RadioGroup>
            </div>
            <div className="space-y-2">
              <Label htmlFor="adjustment-notes">Observação</Label>
              <Textarea id="adjustment-notes" value={notes} onChange={(event) => setNotes(event.target.value)} />
            </div>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
