/**
 * The lots (or serial numbers) of a line of a document, for a product tracked by lot or serial
 * (04 §6.3). A button on the line says the lots given; it opens a dialog where an entry types the
 * lots with their dates (or scans the serial numbers) and an exit picks them from the stock of
 * the warehouse, the first to expire first. Nothing is shown for a product without tracking.
 */
import { useState } from 'react';
import { Plus, Trash2 } from '@/components/icons';
import {
  emptyLot,
  expirationState,
  type LotLine,
  lotQuantityIn,
  lotsMatch,
  lotsSummary,
  lotsTotal,
  serialsOf,
  type Tracking,
  useAvailableLots,
  useProductTracking,
} from '@/api/lots';
import { cn } from '@/lib/utils';
import { formatDate, formatQuantity, parseDecimal } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';

export interface LotsFieldProps {
  productId: string;
  productName: string;
  /** The quantity of the line (pt-BR text) the lots add to */
  quantity: string;
  lots: LotLine[] | undefined;
  onChange: (lots: LotLine[]) => void;
  /** in: the lots come in (typed, with dates); out: they leave the warehouse (picked from its stock) */
  mode: 'in' | 'out';
  warehouseId?: string | null;
  disabled?: boolean;
  /** The tracking of the product when the caller knows it (otherwise it is read) */
  tracking?: Tracking;
}

export function LotsField(props: LotsFieldProps) {
  const read = useProductTracking(props.tracking ? null : props.productId);
  const tracking = props.tracking ?? read;
  const [open, setOpen] = useState(false);
  if (tracking === 'none') return null;
  const matches = lotsMatch(props.lots, props.quantity, tracking);
  const summary = lotsSummary(
    (props.lots ?? []).filter((lot) => lot.code.trim()),
    tracking,
  );
  const noun = tracking === 'serial' ? 'séries' : 'lotes';
  return (
    <>
      <button
        type="button"
        disabled={props.disabled}
        onClick={() => setOpen(true)}
        className={cn('mt-0.5 block max-w-full truncate text-start text-xs hover:underline disabled:no-underline', matches ? 'text-muted-foreground' : 'text-amber-600 dark:text-amber-500')}
        aria-label={`${tracking === 'serial' ? 'Números de série' : 'Lotes'} de ${props.productName}`}
      >
        {summary ? `${tracking === 'serial' ? 'Séries' : 'Lotes'}: ${summary}` : `Informar ${noun}`}
        {summary && !matches && ' — não somam a quantidade'}
      </button>
      {open && <LotsDialog {...props} tracking={tracking} onClose={() => setOpen(false)} />}
    </>
  );
}

function LotsDialog({ productId, productName, quantity, lots, onChange, mode, warehouseId, tracking, onClose }: LotsFieldProps & { tracking: Tracking; onClose: () => void }) {
  const [lines, setLines] = useState<LotLine[]>(() => (lots?.length ? lots : mode === 'in' && tracking === 'lot' ? [emptyLot()] : []));
  const [batchCode, setBatchCode] = useState(lots?.[0]?.batchCode ?? '');
  const [expiry, setExpiry] = useState(lots?.[0]?.expirationDate ?? '');
  const [serialText, setSerialText] = useState(() => (lots ?? []).map((lot) => lot.code).join('\n'));
  const serial = tracking === 'serial';
  const current: LotLine[] = serial && mode === 'in' ? serialsOf(serialText).map((code) => ({ ...emptyLot(), code, quantity: '1', batchCode, expirationDate: expiry })) : lines;
  const total = lotsTotal(current, tracking);
  const wanted = Number(parseDecimal(quantity) ?? 0) || 0;
  const done = total === wanted;

  return (
    <Dialog open onOpenChange={(value) => !value && onClose()}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>
            {serial ? 'Números de série' : 'Lotes'} — {productName}
          </DialogTitle>
          <DialogDescription>
            {mode === 'in'
              ? serial
                ? 'Digite ou leia um número de série por linha: um para cada unidade que entra.'
                : 'O lote de cada parte da quantidade, com a validade.'
              : serial
                ? 'Marque os números de série que saem, ou leia o código de cada um.'
                : 'De que lotes sai a quantidade: o que vence primeiro aparece primeiro.'}
          </DialogDescription>
        </DialogHeader>
        {mode === 'in' && serial && <div className="grid gap-3 sm:grid-cols-2">
          <label>Lote das séries (opcional)<Input maxLength={100} value={batchCode} onChange={e => setBatchCode(e.target.value)} /></label>
          <label>Validade das séries<Input type="date" value={expiry} onChange={e => setExpiry(e.target.value)} /></label>
        </div>}
        {mode === 'in' && serial && <Textarea aria-label="Números de série" className="min-h-40 font-mono" value={serialText} onChange={(event) => setSerialText(event.target.value)} autoFocus />}
        {mode === 'in' && !serial && <EntryLots lines={lines} onChange={setLines} />}
        {mode === 'out' && <ExitLots productId={productId} warehouseId={warehouseId} serial={serial} lines={lines} onChange={setLines} />}
        <p className={cn('text-sm', done ? 'text-muted-foreground' : 'text-amber-600 dark:text-amber-500')}>
          {serial ? `${total} de ${formatQuantity(wanted)} unidade(s)` : `Total dos lotes: ${formatQuantity(total)} de ${formatQuantity(wanted)}`}
        </p>
        <DialogFooter>
          <Button type="button" variant="outline" onClick={onClose}>
            Cancelar
          </Button>
          <Button
            type="button"
            onClick={() => {
              onChange(current.filter((lot) => lot.code.trim()));
              onClose();
            }}
          >
            Usar estes {serial ? 'números' : 'lotes'}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

function EntryLots({ lines, onChange }: { lines: LotLine[]; onChange: (lines: LotLine[]) => void }) {
  const set = (index: number, patch: Partial<LotLine>) => onChange(lines.map((line, i) => (i === index ? { ...line, ...patch } : line)));
  return (
    <div className="space-y-3">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Lote</TableHead>
            <TableHead className="w-24 text-end">Qtd.</TableHead>
            <TableHead className="w-36">Validade</TableHead>
            <TableHead className="w-36">Fabricação</TableHead>
            <TableHead className="w-10" />
          </TableRow>
        </TableHeader>
        <TableBody>
          {lines.map((line, index) => (
            <TableRow key={index}>
              <TableCell>
                <Input className="h-8" aria-label="Lote" value={line.code} onChange={(event) => set(index, { code: event.target.value, lotId: undefined })} autoFocus={index === lines.length - 1} />
              </TableCell>
              <TableCell>
                <Input className="h-8 text-end" inputMode="decimal" aria-label="Quantidade do lote" value={line.quantity} onChange={(event) => set(index, { quantity: event.target.value })} />
              </TableCell>
              <TableCell>
                <Input className="h-8" type="date" aria-label="Validade" value={line.expirationDate} onChange={(event) => set(index, { expirationDate: event.target.value })} />
              </TableCell>
              <TableCell>
                <Input className="h-8" type="date" aria-label="Fabricação" value={line.manufacturingDate} onChange={(event) => set(index, { manufacturingDate: event.target.value })} />
              </TableCell>
              <TableCell>
                <Button type="button" variant="ghost" size="icon-sm" aria-label="Remover lote" onClick={() => onChange(lines.filter((_, i) => i !== index))}>
                  <Trash2 />
                </Button>
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
      <Button type="button" variant="outline" size="sm" onClick={() => onChange([...lines, emptyLot()])}>
        <Plus /> Outro lote
      </Button>
    </div>
  );
}

function ExitLots({ productId, warehouseId, serial, lines, onChange }: { productId: string; warehouseId?: string | null; serial: boolean; lines: LotLine[]; onChange: (lines: LotLine[]) => void }) {
  const available = useAvailableLots(productId, warehouseId);
  const [code, setCode] = useState('');
  const picked = new Map(lines.map((line) => [line.code, line]));
  const stock = available.data ?? [];
  const known = new Set(stock.map((lot) => lot.code));
  const set = (lotCode: string, quantity: string) => {
    const without = lines.filter((line) => line.code !== lotCode);
    onChange(quantity ? [...without, { ...(lines.find((line) => line.code === lotCode) ?? emptyLot()), code: lotCode, quantity }] : without);
  };
  const add = () => {
    const typed = code.trim();
    if (!typed) return;
    if (!picked.has(typed)) onChange([...lines, { ...emptyLot(), code: typed, quantity: '1' }]);
    setCode('');
  };
  return (
    <div className="space-y-3">
      <form
        className="flex items-end gap-2"
        onSubmit={(event) => {
          event.preventDefault();
          add();
        }}
      >
        <div className="flex-1 space-y-1.5">
          <Label htmlFor="lot-code">{serial ? 'Ler número de série' : 'Ler lote'}</Label>
          <Input id="lot-code" value={code} onChange={(event) => setCode(event.target.value)} autoFocus />
        </div>
        <Button type="submit" variant="outline">
          <Plus /> Incluir
        </Button>
      </form>
      <div className="max-h-72 overflow-y-auto">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{serial ? 'Série' : 'Lote'}</TableHead>
              {!serial && <TableHead className="w-32">Validade</TableHead>}
              <TableHead className="w-24 text-end">No depósito</TableHead>
              <TableHead className="w-28 text-end">{serial ? 'Sai' : 'Qtd. que sai'}</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {available.isLoading && (
              <TableRow>
                <TableCell colSpan={4} className="text-center text-muted-foreground">
                  Carregando…
                </TableCell>
              </TableRow>
            )}
            {!available.isLoading && stock.length === 0 && lines.length === 0 && (
              <TableRow>
                <TableCell colSpan={4} className="text-center text-muted-foreground">
                  Nenhum {serial ? 'número de série' : 'lote'} com saldo neste depósito.
                </TableCell>
              </TableRow>
            )}
            {stock.map((lot) => {
              const state = expirationState(lot.expirationDate);
              const line = picked.get(lot.code);
              return (
                <TableRow key={lot.id}>
                  <TableCell className="font-mono">{lot.code}</TableCell>
                  {!serial && <TableCell className={cn(state === 'expired' && 'text-destructive', state === 'soon' && 'text-amber-600')}>{formatDate(lot.expirationDate)}</TableCell>}
                  <TableCell className="text-end text-muted-foreground">{formatQuantity(lotQuantityIn(lot, warehouseId))}</TableCell>
                  <TableCell className="text-end">
                    {serial ? (
                      <Checkbox aria-label={`Sai ${lot.code}`} checked={!!line} onCheckedChange={(value) => set(lot.code, value ? '1' : '')} />
                    ) : (
                      <Input className="h-8 text-end" inputMode="decimal" aria-label={`Quantidade do lote ${lot.code}`} value={line?.quantity ?? ''} onChange={(event) => set(lot.code, event.target.value)} />
                    )}
                  </TableCell>
                </TableRow>
              );
            })}
            {lines
              .filter((line) => !known.has(line.code))
              .map((line) => (
                <TableRow key={`typed-${line.code}`}>
                  <TableCell className="font-mono">{line.code}</TableCell>
                  {!serial && <TableCell>—</TableCell>}
                  <TableCell className="text-end text-amber-600">sem saldo aqui</TableCell>
                  <TableCell className="text-end">
                    {serial ? (
                      <Button type="button" variant="ghost" size="icon-sm" aria-label={`Remover ${line.code}`} onClick={() => set(line.code, '')}>
                        <Trash2 />
                      </Button>
                    ) : (
                      <Input className="h-8 text-end" inputMode="decimal" aria-label={`Quantidade do lote ${line.code}`} value={line.quantity} onChange={(event) => set(line.code, event.target.value)} />
                    )}
                  </TableCell>
                </TableRow>
              ))}
          </TableBody>
        </Table>
      </div>
    </div>
  );
}
