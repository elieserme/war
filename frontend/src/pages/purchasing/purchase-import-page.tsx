/**
 * Importar NF-e (/purchasing/receipts/import, 04 §7): the note of the supplier, from its XML or
 * retrieved by key from company storage; then each item is linked to a product of the company (the
 * one the API found is suggested) or marked to be registered from the note, and the import makes
 * the draft receipt, the products marked and the supplier when new, in one transaction.
 */
import { type ChangeEvent, type DragEvent, type ReactNode, useEffect, useRef, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { toast } from 'sonner';
import { AlertTriangle, CirclePlus, FileCode, KeyRound, LoaderCircle, PackageCheck, Pencil, Save, Search, Upload, X } from '@/components/icons';
import { api, ApiError, errorMessage } from '@/api/client';
import { createNfeImport } from '@/api/nfe-import';
import {
  NFE_MATCH,
  type NfeChoice,
  type NfeItem,
  type NfePreview,
  initialChoices,
  nfeImportBody,
  nfeUnitCost,
  unresolved,
} from '@/api/purchases';
import { useUnits } from '@/api/registers';
import { usePaymentTerms } from '@/api/sales';
import { useWarehouses } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { useStore } from '@/providers/store-provider';
import { formatCpf, formatDate, formatMoney, formatQuantity } from '@/shared/format';
import { formatCnpj } from '@/shared/documents';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { FormAlert } from '@/components/erp/form-alert';
import { ProductSearch } from '@/components/erp/pickers';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { useUnsavedChanges } from '@/hooks/use-unsaved-changes';
import { errorsOf } from './purchase-lines';

const NONE = '__none__';
const formatDocument = (document: string) => (document.length === 11 ? formatCpf(document) : formatCnpj(document));
/** The largest XML taken (a note of 500 items is far less). */
const MAX_XML = 5 * 1024 * 1024;

function Field({ label, htmlFor, children }: { label: string; htmlFor?: string; children: ReactNode }) {
  return (
    <div className="space-y-2">
      <Label htmlFor={htmlFor}>{label}</Label>
      {children}
    </div>
  );
}

/** Step 1: the XML of the note (a file chosen or dropped) or its access key. */
function NoteSource({ onRead }: { onRead: (preview: NfePreview) => void }) {
  const fileInput = useRef<HTMLInputElement>(null);
  const [key, setKey] = useState('');
  const [dragging, setDragging] = useState(false);
  const parse = useMutation({
    mutationFn: (xml: string) => api.post<NfePreview>('/purchase-receipts/parse-nfe-xml', { xml }),
    onSuccess: onRead,
  });
  const fetchByKey = useMutation({
    mutationFn: (key: string) => api.post<NfePreview | { key: string; receipt: NfePreview['receipt'] }>(
      '/purchase-receipts/nfe-by-key', { key },
    ),
    onSuccess: (result) => {
      if ('items' in result) onRead(result);
    },
  });
  const digits = key.replace(/\D/g, '');

  const lookup = fetchByKey.data?.key === digits && !('items' in fetchByKey.data) ? fetchByKey.data : null;

  async function read(file: File | undefined) {
    if (!file) return;
    if (file.size > MAX_XML) {
      toast.error('O arquivo é grande demais para um XML de NF-e.');
      return;
    }
    parse.mutate(await file.text());
  }

  const onDrop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setDragging(false);
    void read(event.dataTransfer.files[0]);
  };

  const error = parse.error ?? fetchByKey.error;
  return (
    <Card className="max-w-3xl">
      <CardHeader>
        <CardTitle>Nota fiscal do fornecedor</CardTitle>
        <CardDescription>Traga os itens da NF-e de compra: o arquivo XML que o fornecedor enviou ou a chave de acesso da nota.</CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        {error && <FormAlert message={errorMessage(error)} />}
        <Tabs defaultValue="xml">
          <TabsList>
            <TabsTrigger value="xml">
              <FileCode /> Arquivo XML
            </TabsTrigger>
            <TabsTrigger value="key">
              <KeyRound /> Chave de acesso
            </TabsTrigger>
          </TabsList>
          <TabsContent value="xml" className="pt-3">
            <div
              role="button"
              tabIndex={0}
              aria-label="Escolher o XML da NF-e"
              onClick={() => fileInput.current?.click()}
              onKeyDown={(event) => (event.key === 'Enter' || event.key === ' ') && fileInput.current?.click()}
              onDragOver={(event) => {
                event.preventDefault();
                setDragging(true);
              }}
              onDragLeave={() => setDragging(false)}
              onDrop={onDrop}
              className={`flex cursor-pointer flex-col items-center gap-2 rounded-lg border-2 border-dashed p-10 text-center transition-colors ${dragging ? 'border-primary bg-accent' : 'border-border hover:bg-accent/50'}`}
            >
              {parse.isPending ? <LoaderCircle className="size-8 animate-spin text-muted-foreground" /> : <Upload className="size-8 text-muted-foreground" />}
              <div className="font-medium text-foreground">{parse.isPending ? 'Lendo a nota…' : 'Arraste o XML aqui ou clique para escolher'}</div>
              <div className="text-sm text-muted-foreground">O arquivo .xml da NF-e (nfeProc) recebido do fornecedor</div>
            </div>
            <input
              ref={fileInput}
              type="file"
              accept=".xml,text/xml,application/xml"
              className="hidden"
              data-testid="nfe-xml-file"
              onChange={(event: ChangeEvent<HTMLInputElement>) => {
                void read(event.target.files?.[0]);
                event.target.value = '';
              }}
            />
          </TabsContent>
          <TabsContent value="key" className="space-y-3 pt-3">
            <Field label="Chave de acesso (44 dígitos)" htmlFor="nfe-key">
              <div className="flex gap-2">
                <Input
                  id="nfe-key"
                  inputMode="numeric"
                  autoComplete="off"
                  placeholder="0000 0000 0000 0000 0000 0000 0000 0000 0000 0000 0000"
                  value={key}
                  onChange={(event) => setKey(event.target.value)}
                  disabled={fetchByKey.isPending}
                  onKeyDown={(event) => event.key === 'Enter' && digits.length === 44 && fetchByKey.mutate(digits)}
                />
                <Button type="button" disabled={digits.length !== 44 || fetchByKey.isPending} onClick={() => fetchByKey.mutate(digits)}>
                  {fetchByKey.isPending ? <LoaderCircle className="animate-spin" /> : <Search />} Buscar
                </Button>
              </div>
            </Field>
            <p className="text-xs text-muted-foreground">
              {digits.length}/44 dígitos. A busca consulta os recebimentos e os arquivos da empresa.
            </p>
            {lookup && (
              <FormAlert variant="info" message={lookup.receipt ? (
                <>Nota vinculada ao recebimento{' '}
                  <Link className="underline" to={`/purchasing/receipts/${lookup.receipt.id}`}>{lookup.receipt.code}</Link>.
                </>
              ) : 'Chave válida. Para importar a nota, selecione o arquivo na aba Arquivo XML.'} />
            )}
          </TabsContent>
        </Tabs>
      </CardContent>
    </Card>
  );
}

function MatchBadge({ choice }: { choice: NfeChoice }) {
  if (choice.mode === 'create') return <Badge variant="secondary">Novo cadastro</Badge>;
  if (!choice.product) return <Badge variant="destructive">Sem produto</Badge>;
  if (choice.match) return <Badge variant="outline">{NFE_MATCH[choice.match]}</Badge>;
  return <Badge variant="outline">Escolhido</Badge>;
}

/** The product of an item: the one linked, a search to link another, or the new product. */
function ItemProduct({
  item,
  choice,
  onChange,
  canCreate,
  units,
  error,
}: {
  item: NfeItem;
  choice: NfeChoice;
  onChange: (patch: Partial<NfeChoice>) => void;
  canCreate: boolean;
  units: { id: string; code: string }[];
  error?: string;
}) {
  const [searching, setSearching] = useState(!choice.product && choice.mode === 'link');
  useEffect(() => {
    if (choice.mode === 'link' && !choice.product) setSearching(true);
  }, [choice.mode, choice.product]);

  if (choice.mode === 'create') {
    return (
      <div className="space-y-2">
        <div className="grid gap-2 sm:grid-cols-[1fr_120px]">
          <Input className="h-8" aria-label="Nome do novo produto" value={choice.name} onChange={(event) => onChange({ name: event.target.value })} />
          <Input className="h-8" aria-label="SKU do novo produto" placeholder={item.code} value={choice.sku} onChange={(event) => onChange({ sku: event.target.value })} />
        </div>
        <div className="grid gap-2 sm:grid-cols-[120px_1fr_auto]">
          <Select value={choice.unitId || NONE} onValueChange={(value) => onChange({ unitId: value === NONE ? '' : value })}>
            <SelectTrigger size="sm" aria-label="Unidade do novo produto">
              <SelectValue placeholder="Unidade" />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={NONE}>Unidade</SelectItem>
              {units.map((unit) => (
                <SelectItem key={unit.id} value={unit.id}>
                  {unit.code}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <Input
            className="h-8"
            inputMode="decimal"
            aria-label="Preço de venda do novo produto"
            placeholder="Preço de venda (R$)"
            value={choice.salePrice}
            onChange={(event) => onChange({ salePrice: event.target.value })}
          />
          <Button type="button" size="sm" variant="ghost" onClick={() => onChange({ mode: 'link' })}>
            <X /> Vincular
          </Button>
        </div>
        {error && <div className="text-xs text-destructive">{error}</div>}
      </div>
    );
  }

  return (
    <div className="space-y-2">
      {choice.product && !searching ? (
        <div className="flex items-center gap-2">
          <div className="min-w-0 grow">
            <div className="truncate font-medium text-foreground">{choice.product.name}</div>
            <div className="truncate text-xs text-muted-foreground">
              {choice.product.sku}
              {choice.product.salePrice && ` · venda ${formatMoney(choice.product.salePrice)}`}
            </div>
          </div>
          <Button type="button" size="icon-sm" variant="ghost" aria-label={`Trocar o produto de ${item.description}`} onClick={() => setSearching(true)}>
            <Pencil />
          </Button>
        </div>
      ) : (
        <div className="flex items-center gap-2">
          <ProductSearch
            className="grow"
            placeholder="Vincular a um produto cadastrado"
            onPick={(product) => {
              onChange({ product: { id: product.id, name: product.name, sku: product.sku, salePrice: product.salePrice }, match: null });
              setSearching(false);
            }}
          />
          {choice.product && (
            <Button type="button" size="icon-sm" variant="ghost" aria-label="Cancelar a troca" onClick={() => setSearching(false)}>
              <X />
            </Button>
          )}
        </div>
      )}
      {canCreate && (searching || !choice.product) && (
        <Button type="button" size="sm" variant="outline" onClick={() => onChange({ mode: 'create' })}>
          <CirclePlus /> Cadastrar produto novo
        </Button>
      )}
      {error && <div className="text-xs text-destructive">{error}</div>}
    </div>
  );
}

/** Step 2: the note read, the product of each item and where the goods go. */
function NoteReview({ preview, onBack }: { preview: NfePreview & { duplicate?: boolean }; onBack: () => void }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { can } = useAuth();
  const { storeId } = useStore();
  const units = useUnits();
  const terms = usePaymentTerms();
  const warehouses = useWarehouses();
  const defaultUnit = (units.data ?? []).find((unit) => unit.code === 'UN')?.id ?? null;
  const [choices, setChoices] = useState<NfeChoice[]>(() => initialChoices(preview, defaultUnit));
  const [warehouseId, setWarehouseId] = useState('');
  const [paymentTermId, setPaymentTermId] = useState('');
  const [generatePayable, setGeneratePayable] = useState(true);
  const { allowLeave } = useUnsavedChanges(true);
  const canCreate = can('products.create');

  // The default unit arrives after the preview: the new products without one take it
  useEffect(() => {
    if (defaultUnit) setChoices((list) => list.map((choice) => (choice.unitId ? choice : { ...choice, unitId: defaultUnit })));
  }, [defaultUnit]);
  // The warehouse: the only one, or the first of the store chosen
  useEffect(() => {
    const list = warehouses.data ?? [];
    if (warehouseId || !list.length) return;
    const ofStore = list.filter((warehouse) => !storeId || warehouse.storeId === storeId);
    if (ofStore.length === 1 || list.length === 1) setWarehouseId((ofStore[0] ?? list[0]).id);
  }, [warehouses.data, warehouseId, storeId]);

  const [submit] = useState(createNfeImport);
  const save = useMutation({
    mutationFn: () => submit(nfeImportBody(preview, choices, { supplierId: null, warehouseId, paymentTermId, generatePayable })),
    onSuccess: (receipt) => {
      allowLeave();
      for (const key of ['purchase-receipts', 'products', 'partners']) queryClient.invalidateQueries({ queryKey: [key] });
      toast.success(receipt.status === 'draft'
        ? `Recebimento ${receipt.code} salvo. Confira e confirme para dar entrada no estoque.`
        : `Recebimento ${receipt.code} localizado. Confira a situação atual.`);
      navigate(`/purchasing/receipts/${receipt.id}`);
    },
  });
  const errors = errorsOf(save.error);
  const uncertain = save.isError && (!(save.error instanceof ApiError) || save.error.status >= 500 || save.error.status === 408);
  const conflict = save.error instanceof ApiError && ['operation_conflict', 'duplicate_invoice', 'nfe_already_received'].includes(save.error.code ?? '');

  const set = (index: number, patch: Partial<NfeChoice>) => setChoices((list) => list.map((choice, i) => (i === index ? { ...choice, ...patch } : choice)));
  const pending = choices.filter(unresolved).length;
  const creating = choices.filter((choice) => choice.mode === 'create').length;
  const supplier = preview.supplier;
  const newSupplier = !supplier.partnerId;
  const supplierBlocked = newSupplier ? !can('partners.create') : !supplier.isSupplier && !can('partners.update');
  const ready = pending === 0 && !!warehouseId && !preview.receipt && !preview.duplicate && !conflict && !supplierBlocked && !save.isPending;

  return (
    <div className="space-y-5">
      <PageToolbar
        title={`NF-e ${preview.number}${preview.series ? ` série ${preview.series}` : ''}`}
        actions={
          <>
            <Button type="button" variant="outline" disabled={save.isPending} onClick={onBack}>
              Outra nota
            </Button>
            <Button type="button" disabled={!ready} onClick={() => save.mutate()}>
              {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} {uncertain ? 'Tentar novamente' : 'Criar recebimento'}
            </Button>
          </>
        }
      />
      {preview.duplicate && !preview.receipt && <FormAlert message="Esta nota já foi importada. Peça a um responsável com acesso ao recebimento para conferir o registro." />}
      {preview.receipt && (
        <FormAlert
          message={
            <>
              Esta nota já está no recebimento{' '}
              <Link className="font-medium underline" to={`/purchasing/receipts/${preview.receipt.id}`}>
                {preview.receipt.code}
              </Link>
              .
            </>
          }
        />
      )}
      {!preview.forThisCompany && (
        <div className="flex items-start gap-2 rounded-md border border-amber-500/40 bg-amber-500/10 p-3 text-sm text-foreground">
          <AlertTriangle className="mt-0.5 size-4 shrink-0 text-amber-600" />
          <span>O destinatário da nota ({formatDocument(preview.recipientDocument)}) não é esta empresa. Confira antes de dar entrada.</span>
        </div>
      )}
      {supplierBlocked && <FormAlert message="O fornecedor desta nota não está cadastrado como fornecedor e você não tem permissão para cadastrá-lo. Peça a quem administra a empresa." />}
      {uncertain ? (
        <FormAlert message="Não foi possível confirmar o resultado. Tente novamente sem alterar a nota. O mesmo envio não cria outro recebimento." />
      ) : conflict ? (
        <FormAlert message="Já existe um recebimento para esta nota ou operação. Selecione Outra nota e leia o XML novamente para conferir o registro." />
      ) : errors.general && <FormAlert message={errors.general} />}

      <div className="grid items-start gap-5 lg:grid-cols-[1fr_380px]">
        <div className="min-w-0 space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>Fornecedor</CardTitle>
            </CardHeader>
            <CardContent className="space-y-1 text-sm">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium text-foreground">{supplier.partnerName ?? supplier.name}</span>
                {newSupplier ? (
                  <Badge variant="secondary">Será cadastrado</Badge>
                ) : !supplier.isSupplier ? (
                  <Badge variant="secondary">Passa a ser fornecedor</Badge>
                ) : (
                  <Badge variant="outline">Cadastrado</Badge>
                )}
              </div>
              <div className="text-muted-foreground">
                {formatDocument(supplier.document)}
                {supplier.city && ` · ${supplier.city}${supplier.state ? `/${supplier.state}` : ''}`}
              </div>
              <div className="text-muted-foreground">
                Emissão {formatDate(preview.issueDate)} · Chave <span className="break-all font-mono text-xs">{preview.key}</span>
              </div>
            </CardContent>
          </Card>

        </div>
        <Card>
          <CardHeader>
            <CardTitle>Recebimento</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <Field label="Depósito">
              <Select value={warehouseId || NONE} onValueChange={(value) => setWarehouseId(value === NONE ? '' : value)}>
                <SelectTrigger aria-label="Depósito">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={NONE}>Escolha o depósito</SelectItem>
                  {(warehouses.data ?? []).map((warehouse) => (
                    <SelectItem key={warehouse.id} value={warehouse.id}>
                      {warehouse.name} ({warehouse.code})
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            <Field label="Condição de pagamento">
              <Select value={paymentTermId || NONE} onValueChange={(value) => setPaymentTermId(value === NONE ? '' : value)}>
                <SelectTrigger aria-label="Condição de pagamento">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={NONE}>À vista</SelectItem>
                  {(terms.data ?? []).map((term) => (
                    <SelectItem key={term.id} value={term.id}>
                      {term.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            <div className="flex items-center justify-between gap-3">
              <Label htmlFor="generate-payable">Gerar conta a pagar</Label>
              <Switch id="generate-payable" checked={generatePayable} onCheckedChange={setGeneratePayable} />
            </div>
            <div className="space-y-1.5 border-t border-border pt-4 text-sm">
              <div className="flex justify-between">
                <span className="text-muted-foreground">Produtos</span>
                <span className="text-foreground">{formatMoney(preview.productsTotal)}</span>
              </div>
              {Number(preview.discountAmount) > 0 && (
                <div className="flex justify-between">
                  <span className="text-muted-foreground">Descontos</span>
                  <span className="text-foreground">− {formatMoney(preview.discountAmount)}</span>
                </div>
              )}
              {Number(preview.freightAmount) > 0 && (
                <div className="flex justify-between">
                  <span className="text-muted-foreground">Frete</span>
                  <span className="text-foreground">{formatMoney(preview.freightAmount)}</span>
                </div>
              )}
              {Number(preview.otherCosts) > 0 && (
                <div className="flex justify-between">
                  <span className="text-muted-foreground">Outros custos (IPI, ST, seguro…)</span>
                  <span className="text-foreground">{formatMoney(preview.otherCosts)}</span>
                </div>
              )}
              <div className="flex justify-between pt-1 text-base font-semibold">
                <span className="text-foreground">Total da nota</span>
                <span className="text-foreground" data-testid="nfe-total">
                  {formatMoney(preview.total)}
                </span>
              </div>
              <p className="text-xs text-muted-foreground">O recebimento é criado como rascunho: confira e confirme para dar entrada no estoque.</p>
            </div>
            <Button type="button" className="w-full" disabled={!ready} onClick={() => save.mutate()}>
              {save.isPending ? <LoaderCircle className="animate-spin" /> : <PackageCheck />} Criar recebimento
            </Button>
          </CardContent>
        </Card>
      </div>

      <Card>
        <CardHeader>
          <CardTitle>Itens da nota</CardTitle>
          <CardDescription>
            {pending > 0 ? `${pending} ${pending === 1 ? 'item sem produto' : 'itens sem produto'}: vincule a um produto cadastrado ou cadastre um novo.` : 'Todos os itens têm produto.'}
            {creating > 0 && ` ${creating} ${creating === 1 ? 'produto será cadastrado' : 'produtos serão cadastrados'}.`}
          </CardDescription>
          {canCreate && pending > 0 && (
            <CardAction>
              <Button type="button" size="sm" variant="outline" onClick={() => setChoices((list) => list.map((choice) => (unresolved(choice) ? { ...choice, mode: 'create' } : choice)))}>
                <CirclePlus /> Cadastrar todos sem produto
              </Button>
            </CardAction>
          )}
        </CardHeader>
        <CardContent>
          <div className="overflow-x-auto">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="min-w-56">Item da nota</TableHead>
                  <TableHead className="min-w-80">Produto</TableHead>
                  <TableHead className="w-28 text-end">Qtd. no estoque</TableHead>
                  <TableHead className="w-28 text-end">Custo unit.</TableHead>
                  <TableHead className="w-28 text-end">Novo preço</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {preview.items.map((item, index) => {
                  const choice = choices[index];
                  const cost = nfeUnitCost(item, choice.quantity);
                  return (
                    <TableRow key={item.number} aria-label={item.description} className="align-top">
                      <TableCell>
                        <div className="font-medium text-foreground">{item.description}</div>
                        <div className="text-xs text-muted-foreground">
                          {item.number}. Cód. {item.code}
                          {item.barcode && ` · ${item.barcode}`}
                          {item.ncm && ` · NCM ${item.ncm}`}
                        </div>
                        <div className="text-xs text-muted-foreground">
                          {formatQuantity(item.quantity)} {item.unit} × {formatMoney(item.unitCost)} = {formatMoney(item.total)}
                          {Number(item.discountAmount) > 0 && ` (− ${formatMoney(item.discountAmount)})`}
                        </div>
                        <div className="mt-1">
                          <MatchBadge choice={choice} />
                        </div>
                      </TableCell>
                      <TableCell>
                        <ItemProduct
                          item={item}
                          choice={choice}
                          onChange={(patch) => set(index, patch)}
                          canCreate={canCreate}
                          units={units.data ?? []}
                          error={errors.items[index]}
                        />
                      </TableCell>
                      <TableCell>
                        <Input
                          className="h-8 text-end"
                          inputMode="decimal"
                          aria-label={`Quantidade no estoque de ${item.description}`}
                          value={choice.quantity}
                          onChange={(event) => set(index, { quantity: event.target.value })}
                        />
                      </TableCell>
                      <TableCell className="text-end text-foreground">{cost === null ? '—' : formatMoney(cost)}</TableCell>
                      <TableCell>
                        {choice.mode === 'link' && (
                          <Input
                            className="h-8 text-end"
                            inputMode="decimal"
                            aria-label={`Novo preço de venda de ${item.description}`}
                            placeholder="manter"
                            value={choice.newSalePrice}
                            onChange={(event) => set(index, { newSalePrice: event.target.value })}
                          />
                        )}
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          </div>
          <p className="mt-3 text-xs text-muted-foreground">
            Comprou em caixa e vende por unidade? Informe a quantidade na unidade do estoque: o custo unitário é o valor do item dividido por ela.
          </p>
        </CardContent>
      </Card>
    </div>
  );
}

export function PurchaseImportPage() {
  const [preview, setPreview] = useState<NfePreview | null>(null);
  // Each note read starts its choices again
  const [round, setRound] = useState(0);
  if (preview) return <NoteReview key={round} preview={preview} onBack={() => setPreview(null)} />;
  return (
    <div className="space-y-5">
      <PageToolbar title="Importar NF-e de compra" />
      <NoteSource
        onRead={(read) => {
          setRound((n) => n + 1);
          setPreview(read);
        }}
      />
    </div>
  );
}
