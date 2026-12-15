/** The lines of a purchase order or receipt: search a product, then quantity, cost and discount. */
import { Trash2 } from '@/components/icons';
import { ApiError, errorMessage } from '@/api/client';
import { addLine, type PurchaseLine, purchaseTotals } from '@/api/purchases';
import { fromCents } from '@/api/sales';
import { formatMoney } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { ProductSearch } from '@/components/erp/pickers';
import { LotsField } from '@/components/erp/lots-field';

/** The 422 of the server on a line ("items[2].quantity") or on the document. */
export function errorsOf(error: unknown): { items: Record<number, string>; general: string | null } {
  const items: Record<number, string> = {};
  if (!(error instanceof ApiError)) return { items, general: error ? errorMessage(error) : null };
  const leftover: string[] = [];
  for (const [path, messages] of Object.entries(error.fieldErrors)) {
    const match = /^items\[(\d+)\]/.exec(path);
    if (match) items[Number(match[1])] = messages[0];
    else leftover.push(messages[0]);
  }
  return { items, general: leftover[0] ?? (Object.keys(items).length ? null : errorMessage(error)) };
}

export function PurchaseLines({
  lines,
  onChange,
  errors,
  receipt = false,
  title = 'Itens',
  warehouseId,
}: {
  lines: PurchaseLine[];
  onChange: (lines: PurchaseLine[]) => void;
  errors: Record<number, string>;
  /** Receipts also take the new sale price. */
  receipt?: boolean;
  title?: string;
  /** Receipts: where the goods (and their lots) come in */
  warehouseId?: string | null;
}) {
  const totals = purchaseTotals(lines, '0', '0');
  const setLine = (key: string, patch: Partial<PurchaseLine>) => onChange(lines.map((line) => (line.key === key ? { ...line, ...patch } : line)));
  return (
    <Card>
      <CardHeader>
        <CardTitle>{title}</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        <ProductSearch onPick={(product) => onChange(addLine(lines, product))} />
        {lines.length === 0 ? (
          <p className="py-6 text-center text-sm text-muted-foreground">Busque os produtos acima para incluir.</p>
        ) : (
          <div className="overflow-x-auto">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="min-w-52">Produto</TableHead>
                  <TableHead className="w-24 text-end">Qtd.</TableHead>
                  <TableHead className="w-28 text-end">Custo unit.</TableHead>
                  <TableHead className="w-24 text-end">Desconto</TableHead>
                  {receipt && <TableHead className="w-28 text-end">Novo preço</TableHead>}
                  <TableHead className="w-28 text-end">Total</TableHead>
                  <TableHead className="w-10" />
                </TableRow>
              </TableHeader>
              <TableBody>
                {lines.map((line, index) => (
                  <TableRow key={line.key} aria-label={line.name}>
                    <TableCell>
                      <div className="font-medium text-foreground">{line.name}</div>
                      {line.salePrice && receipt && <div className="text-xs text-muted-foreground">Venda atual {formatMoney(line.salePrice)}</div>}
                      {receipt && (
                        <LotsField
                          productId={line.productId}
                          productName={line.name}
                          quantity={line.quantity}
                          lots={line.lots}
                          onChange={(lots) => setLine(line.key, { lots })}
                          mode="in"
                          warehouseId={warehouseId}
                        />
                      )}
                      {errors[index] && <div className="text-xs text-destructive">{errors[index]}</div>}
                    </TableCell>
                    <TableCell>
                      <Input className="h-8 text-end" inputMode="decimal" aria-label="Quantidade" value={line.quantity} onChange={(event) => setLine(line.key, { quantity: event.target.value })} />
                    </TableCell>
                    <TableCell>
                      <Input className="h-8 text-end" inputMode="decimal" aria-label="Custo unitário" value={line.unitCost} onChange={(event) => setLine(line.key, { unitCost: event.target.value })} />
                    </TableCell>
                    <TableCell>
                      <Input className="h-8 text-end" inputMode="decimal" aria-label="Desconto" placeholder="0,00" value={line.discount} onChange={(event) => setLine(line.key, { discount: event.target.value })} />
                    </TableCell>
                    {receipt && (
                      <TableCell>
                        <Input className="h-8 text-end" inputMode="decimal" aria-label="Novo preço de venda" placeholder="manter" value={line.newSalePrice} onChange={(event) => setLine(line.key, { newSalePrice: event.target.value })} />
                      </TableCell>
                    )}
                    <TableCell className="text-end font-medium text-foreground">{formatMoney(fromCents(totals.lines[index]))}</TableCell>
                    <TableCell>
                      <Button type="button" variant="ghost" size="icon-sm" aria-label={`Remover ${line.name}`} onClick={() => onChange(lines.filter((each) => each.key !== line.key))}>
                        <Trash2 />
                      </Button>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        )}
      </CardContent>
    </Card>
  );
}
