import { useRef, useState, type FormEvent } from 'react';
import { useMutation } from '@tanstack/react-query';
import { api, ApiError, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { operationId } from './fiscal-next';
import { TaxResults, type TaxReport } from './tax-results';

type Product = { id: string; name: string; sku: string; kind: string; salePrice: string };
const states = 'AC AL AP AM BA CE DF ES GO MA MT MS MG PA PB PR PE PI RJ RN RS RO RR SC SP SE TO'.split(' ');
const field = 'mt-1 block w-full rounded-md border bg-background p-2';
const errors: Record<string, string> = {
  tax_rule_incomplete: 'A regra não define como tratar outras despesas.',
  classification_missing: 'Confira o NCM ou o código de serviço no cadastro do item.',
  classification_invalid: 'Confira a origem e a classificação do produto.',
  missing_variant: 'O item não possui uma variação padrão ativa.',
  unsupported_scenario: 'Confira o destino, o destinatário e a operação.',
  invalid_item: 'Confira a quantidade, os valores, o desconto e as datas.',
};

function problem(e: unknown) {
  if (e instanceof ApiError) {
    if (e.code === 'tax_rule_missing') {
      return 'field' in e.problem && e.problem.field === 'compareTo'
        ? 'Não há regra vigente para a segunda competência.'
        : 'Não há regra vigente para a primeira competência e o cenário selecionado.';
    }
    if (e.status === 404) return 'Confira o cadastro do emitente e do item neste estabelecimento.';
    if (e.code && errors[e.code]) return errors[e.code];
  }
  return errorMessage(e);
}

function amount(value: string, places: number) {
  if (!new RegExp('^[0-9]+([.,][0-9]{1,' + places + '})?$').test(value)) return NaN;
  return Number(value.replace(',', '.'));
}

function Scenario({ product, base, canSave }: { product: Product; base: string; canSave: boolean }) {
  const pendingId = useRef<string | null>(null);
  const [comparing, compare] = useState(false);
  const service = product.kind === 'service';
  const [warning, setWarning] = useState('');
  const run = useMutation({
    mutationFn: ({ path, body }: { path: string; body: object }) => api.post<TaxReport>(path, body),
    retry: false,
  });
  function clear() {
    pendingId.current = null;
    setWarning('');
    run.reset();
  }
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (run.isPending) return;
    const save = canSave && (event.nativeEvent as SubmitEvent).submitter?.getAttribute('value') === 'save';
    setWarning('');
    run.reset();
    const data = new FormData(event.currentTarget);
    const read = (key: string) => String(data.get(key) ?? '').trim();
    const competence = read('competence');
    const later = read('compareTo');
    if (save && later) {
      setWarning('Grave apenas uma competência por vez.');
      return;
    }
    if (!competence || (later && later <= competence)) {
      setWarning('A segunda competência deve ser posterior à primeira.');
      return;
    }
    const amounts = {
      quantity: amount(read('quantity'), 4),
      unitPrice: amount(read('unitPrice'), 4),
      discount: amount(read('discount') || '0', 2),
      freight: amount(read('freight') || '0', 2),
      other: amount(read('other') || '0', 2),
    };
    if (amounts.quantity <= 0 || Object.values(amounts).some(n => !Number.isFinite(n) || n > 100000000)) {
      setWarning('Use quantidade positiva e valores sem separador de milhar. Quantidade e preço aceitam quatro casas decimais, os demais valores aceitam duas.');
      return;
    }
    if (save) pendingId.current ??= operationId();
    run.mutate({
      path: base + '/tax/' + (later ? 'compare?compareTo=' + encodeURIComponent(later) : save ? 'calculations' : 'simulate'),
      body: {
        id: save ? pendingId.current : operationId(), productId: product.id, competence, operation: service ? 'service' : 'sale',
        destination: read('destination'), recipient: read('recipient'), amounts,
        ...(service ? { municipality: read('municipality') } : {}),
      },
    });
  }

  return (
    <div className="space-y-4">
      <form onSubmit={submit} onChange={clear}>
        <fieldset disabled={run.isPending} className="space-y-4 rounded-xl border p-4">
          <legend className="px-2 font-medium">{product.name} · {service ? 'Serviço' : 'Venda'} · Variação padrão</legend>
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <label>Competência<input className={field} type="date" name="competence" required
              defaultValue={new Date().toLocaleDateString('sv-SE', { timeZone: 'America/Sao_Paulo' })} /></label>
            <label>Comparar com (opcional)<input className={field} type="date" name="compareTo" onChange={event => compare(!!event.target.value)} /></label>
            <label>UF de destino<select className={field} name="destination" required defaultValue="">
              <option value="" disabled>Selecione a UF</option>
              {states.map(state => <option key={state}>{state}</option>)}
            </select></label>
            <label>Destinatário<select className={field} name="recipient">
              <option value="consumer">Consumidor</option>
              <option value="taxpayer">Contribuinte</option>
              {!service && <option value="exempt">Contribuinte isento</option>}
            </select></label>
            {service && <label>Código IBGE do município<input className={field} name="municipality" inputMode="numeric" required pattern="[0-9]{7}" /></label>}
            <label>Quantidade<input className={field} name="quantity" inputMode="decimal" required defaultValue="1" /></label>
            <label>Preço unitário (R$)<input className={field} name="unitPrice" inputMode="decimal" required defaultValue={String(product.salePrice).replace('.', ',')} /></label>
            <label>Desconto (R$)<input className={field} name="discount" inputMode="decimal" placeholder="0,00" /></label>
            {!service && <>
              <label>Frete (R$)<input className={field} name="freight" inputMode="decimal" placeholder="0,00" /></label>
              <label>Outras despesas (R$)<input className={field} name="other" inputMode="decimal" placeholder="0,00" /></label>
            </>}
          </div>
          <div className="flex flex-wrap gap-2">
            <Button type="submit">{run.isPending ? 'Calculando…' : 'Simular tributos'}</Button>
            {canSave && !comparing && <Button type="submit" value="save" variant="outline"
              disabled={run.isSuccess && run.variables?.path.endsWith('/calculations')}>Calcular e gravar</Button>}
          </div>
        </fieldset>
      </form>
      {(warning || run.error) && <p role="alert">{warning || problem(run.error)}</p>}
      {run.isSuccess && run.variables?.path.endsWith('/calculations') &&
        <p role="status">Cálculo gravado no histórico de simulações.</p>}
      {run.data && <TaxResults report={run.data} />}
    </div>
  );
}

export function TaxSimulator({ base, canSave = false }: { base: string; canSave?: boolean }) {
  const [selected, select] = useState<Product>();
  const search = useMutation({
    mutationFn: (q: string) => api.get<Product[]>('/products', { q, active: true, size: 21 }),
    retry: false,
  });
  return (
    <section className="space-y-4 text-sm">
      <h2 className="text-base font-semibold">Simulador tributário</h2>
      <p>Use uma data para simular ou duas para comparar regras. O cadastro atual do item e do emitente vale para ambas. Nenhum documento será emitido. {canSave && 'Para gravar, use Calcular e gravar com uma única data.'}</p>
      <form className="flex flex-wrap items-end gap-2" onSubmit={event => {
        event.preventDefault();
        const q = String(new FormData(event.currentTarget).get('q') ?? '').trim();
        if (!q || search.isPending) return;
        select(undefined);
        search.mutate(q);
      }}>
        <label className="min-w-0 flex-1">Produto ou serviço
          <input name="q" required pattern=".*\S.*" placeholder="Nome, SKU ou código de barras" className={field}
            disabled={search.isPending} onChange={() => { select(undefined); search.reset(); }} />
        </label>
        <Button type="submit" disabled={search.isPending}>{search.isPending ? 'Buscando…' : 'Buscar'}</Button>
      </form>
      {search.error && <p role="alert">{errorMessage(search.error)}</p>}
      {search.data?.length === 0 && <p role="status">Nenhum item ativo encontrado.</p>}
      {search.data && search.data.length > 0 && <>
        <label className="block">Escolha o item
          <select className={field} value={selected?.id ?? ''} onChange={e => select(search.data?.find(p => p.id === e.target.value))}>
            <option value="">Selecione um item</option>
            {search.data.slice(0, 20).map(p => <option value={p.id} key={p.id}>{p.name} · {p.sku}</option>)}
          </select>
        </label>
        {search.data.length > 20 && <p>Exibindo os primeiros 20 itens. Refine a busca para ver outros resultados.</p>}
      </>}
      {selected && <Scenario canSave={canSave} key={selected.id} product={selected} base={base} />}
    </section>
  );
}
