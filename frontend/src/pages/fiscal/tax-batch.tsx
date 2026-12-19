import { useState, type FormEvent } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { api, ApiError, errorMessage, rawRequest } from '@/api/client';
import { Button } from '@/components/ui/button';
import { date, field, recipients, taxes } from './tax-rule-view';

type Product = { id: string; sku: string; name: string };
type Selection = Product & { quantity: string };
type Input = {
  from: string; to: string; destination: string; recipient: string;
  allProducts: boolean; items: { productId: string; quantity: number }[];
};
type Value = { amount: number; version: number; components: Record<string, number> };
type Impact = {
  tax: string; retained: number; added: number; removed: number;
  before: number; after: number; contribution: number;
};
type Row = Product & {
  quantity: number; price: number; before?: Value; after?: Value; delta: number | null; issue?: string;
};
type Result = {
  revision: string;
  report: { from: string; to: string; rows: Row[]; impacts: Impact[]; covered: number; before: number; after: number; delta: number };
};
const states = 'AC AL AP AM BA CE DF ES GO MA MT MS MG PA PB PR PE PI RJ RN RS RO RR SC SP SE TO'.split(' ');
const issues: Record<string, string> = {
  unit: 'Unidade indisponível', variant: 'Sem variação padrão', ncm: 'Verificar NCM', origin: 'Verificar origem',
  price: 'Verificar preço', first: 'Sem regra inicial', second: 'Sem regra final', both: 'Sem regra nas duas datas',
};
const messages: Record<string, string> = {
  invalid_tax_batch: 'Confira as datas, o destino e as quantidades.',
  issuer_required: 'Cadastre o emitente antes de simular.',
  empty_catalog: 'Não há produtos ativos para simular.',
  batch_too_large: 'O catálogo excede mil produtos. Use a seleção manual em lotes menores.',
  batch_changed: 'O resultado mudou. Simule novamente antes de exportar.',
};
function problem(error: unknown) {
  if (error instanceof ApiError) {
    if (error.code && messages[error.code]) return messages[error.code];
    if (error.status === 404) return 'Confira se os produtos e o estabelecimento ainda estão disponíveis.';
  }
  return errorMessage(error);
}
const money = (value: number | null) => value == null ? '—' :
  value.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL', maximumFractionDigits: 4 });

function Breakdown({ report }: { report: Result['report'] }) {
  const [selected, select] = useState('');
  const details = selected && report.rows.filter(row => !row.issue &&
    (row.before?.components[selected] != null || row.after?.components[selected] != null));
  return (
    <section className="space-y-2 rounded-xl border p-3">
      <h4 className="font-semibold">Impacto por tributo</h4>
      <p>As contagens indicam em quantos produtos o tributo aparece nas duas datas, entra ou sai da regra.
        Inclusões somam o valor final e remoções descontam o valor inicial.</p>
      <div className="overflow-x-auto">
        <table className="w-full text-right whitespace-nowrap tabular-nums [&_th]:p-2 [&_td]:p-2">
          <thead className="bg-muted"><tr>
            <th className="text-left">Tributo</th><th>Nas duas</th><th>Incluído</th><th>Removido</th>
            <th>{date(report.from)}</th><th>{date(report.to)}</th><th>Impacto</th>
          </tr></thead>
          <tbody className="divide-y">{report.impacts.map(item => (
            <tr key={item.tax}>
              <th scope="row" className="text-left">
                <button className="cursor-pointer underline underline-offset-4" type="button"
                  aria-expanded={selected === item.tax} onClick={() => select(selected === item.tax ? '' : item.tax)}>
                  {taxes[item.tax]}
                </button>
              </th>
              <td>{item.retained}</td><td>{item.added}</td><td>{item.removed}</td>
              <td>{money(item.before)}</td><td>{money(item.after)}</td>
              <td className="font-medium">{money(item.contribution)}</td>
            </tr>
          ))}</tbody>
        </table>
      </div>
      {details ? (
        <div className="max-h-72 overflow-auto">
          <table className="w-full text-left whitespace-nowrap tabular-nums [&_td]:p-2 [&_th]:p-2">
            <caption className="p-2 text-left font-medium">Produtos com {taxes[selected]} · {details.length}</caption>
            <thead className="bg-muted"><tr>
              <th>Produto</th><th>{date(report.from)}</th><th>{date(report.to)}</th><th>Presença</th>
            </tr></thead>
            <tbody>{details.map(row => {
              const before = row.before?.components[selected];
              const after = row.after?.components[selected];
              return (
                <tr key={row.id}>
                  <th scope="row">{row.name} · {row.sku}</th>
                  <td>{before == null ? 'Ausente' : money(before)}</td>
                  <td>{after == null ? 'Ausente' : money(after)}</td>
                  <td>{before == null ? 'Incluído' : after == null ? 'Removido' : 'Nas duas'}</td>
                </tr>
              );
            })}</tbody>
          </table>
        </div>
      ) : <p className="text-muted-foreground">Selecione um tributo para consultar os produtos que compõem o total.</p>}
    </section>
  );
}

function Results({ result, path, input }: { result: Result; path: string; input: Input }) {
  const [pending, onlyPending] = useState(false);
  const { report, revision } = result;
  const download = useMutation({
    mutationFn: async (format: string) => {
      const response = await rawRequest(path, { method: 'POST', body: input, query: { format, revision } });
      const url = URL.createObjectURL(await response.blob());
      const link = document.createElement('a');
      link.download = 'lote-' + report.from + '-' + report.to + '.' + format;
      link.href = url;
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 30000);
    },
    retry: false,
  });
  const rows = report.rows.filter(row => !pending || row.issue);
  return (
    <section className="space-y-3">
      <h3 className="font-semibold" role="status">{report.covered} de {report.rows.length} produtos comparáveis</h3>
      <p>Os totais somam os componentes simulados somente dos produtos com regra nas duas datas. Confira as pendências antes de interpretar o resultado.</p>
      {report.covered > 0 && (
        <div className="grid gap-3 sm:grid-cols-3">
          {[[date(report.from), money(report.before)], [date(report.to), money(report.after)], ['Diferença', money(report.delta)]].map(([label, value]) => (
            <div key={label} className="rounded-xl border p-4">{label}<strong className="block text-lg tabular-nums">{value}</strong></div>
          ))}
        </div>
      )}
      {report.impacts?.length > 0 && !pending && <Breakdown report={report} />}
      <div className="flex flex-wrap items-center gap-3">
        <label className="mr-auto"><input type="checkbox" checked={pending} onChange={e => onlyPending(e.target.checked)} /> Somente pendências ({report.rows.length - report.covered})</label>
        <Button variant="outline" disabled={download.isPending} onClick={() => download.mutate('pdf')}>PDF do lote completo</Button>
        <Button variant="outline" disabled={download.isPending} onClick={() => download.mutate('xlsx')}>Excel do lote completo</Button>
      </div>
      {download.error && <p role="alert">{problem(download.error)}</p>}
      {!rows.length ? <p>Nenhuma pendência.</p> : (
        <div className="max-h-[32rem] overflow-auto rounded-lg border">
          <table className="w-full text-left whitespace-nowrap tabular-nums [&_th]:p-3 [&_td]:p-3">
            <thead className="sticky top-0 bg-muted"><tr>
              <th>Produto</th><th>Quantidade</th><th>Preço</th><th>{date(report.from)}</th><th>{date(report.to)}</th><th>Diferença</th><th>Situação</th>
            </tr></thead>
            <tbody className="divide-y">{rows.map(row => (
              <tr key={row.id}>
                <th scope="row">{row.name} · {row.sku}</th>
                <td>{row.quantity.toLocaleString('pt-BR', { maximumFractionDigits: 4 })}</td>
                <td>{money(row.price)}</td>
                {[row.before, row.after].map((value, i) => <td key={i}>{value ? money(value.amount) + ' · v' + value.version : '—'}</td>)}
                <td>{money(row.delta)}</td><td>{row.issue ? issues[row.issue] : 'Comparável'}</td>
              </tr>
            ))}</tbody>
          </table>
        </div>
      )}
    </section>
  );
}

export function TaxBatch({ base, scope }: { base: string; scope: string }) {
  const path = base + '/tax/batch';
  const [all, setAll] = useState(false);
  const [items, choose] = useState<Selection[]>([]);
  const [q, search] = useState('');
  const [page, go] = useState(0);
  const [warning, warn] = useState('');
  const catalog = useQuery({
    queryKey: ['fiscal-next', scope, 'batch-products', q, page],
    queryFn: () => api.page<Product>('/products', { active: true, kind: 'product', q, page, size: 10 }),
    enabled: !all,
    retry: false,
  });
  const run = useMutation({ mutationFn: (input: Input) => api.post<Result>(path, input), retry: false });
  function clear() {
    warn('');
    run.reset();
  }
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (run.isPending) return;
    clear();
    const form = new FormData(event.currentTarget);
    const read = (key: string) => String(form.get(key) ?? '');
    if (read('from') >= read('to')) return warn('A segunda competência deve ser posterior à primeira.');
    if (!all && !items.length) return warn('Selecione pelo menos um produto.');
    const selected = all ? [] : items.map(item => ({
      productId: item.id,
      quantity: /^[0-9]+([.,][0-9]{1,4})?$/.test(item.quantity.trim()) ? Number(item.quantity.replace(',', '.')) : 0,
    }));
    if (selected.some(item => item.quantity <= 0 || item.quantity > 100000000))
      return warn('Use quantidades positivas de até 100 milhões com no máximo quatro casas decimais.');
    run.mutate({ from: read('from'), to: read('to'), destination: read('destination'),
      recipient: read('recipient'), allProducts: all, items: selected });
  }

  return (
    <section className="space-y-4 text-sm">
      <h2 className="text-base font-semibold">Simulação tributária em lote</h2>
      <p>Compare vendas pelo preço atual da variação padrão, sem desconto, frete ou despesas. Até mil produtos ativos, sem serviços. Nenhum cálculo será gravado.</p>
      <fieldset disabled={run.isPending} className="space-y-3">
        <label><input type="checkbox" checked={all} onChange={e => { clear(); setAll(e.target.checked); }} /> Todo o catálogo de produtos · uma unidade de cada</label>
        {!all && <>
          <form className="flex flex-wrap items-end gap-2" onSubmit={event => {
            event.preventDefault();
            go(0);
            search(String(new FormData(event.currentTarget).get('query') ?? '').trim());
          }}>
            <label className="flex-1">Produto, SKU ou código de barras<input className={field} name="query" maxLength={150} /></label>
            <Button type="submit" variant="outline">Buscar</Button>
          </form>
          {catalog.error && <p role="alert">{errorMessage(catalog.error)}</p>}
          {catalog.isPending && <p>Consultando produtos…</p>}
          {catalog.data?.total === 0 && <p>Nenhum produto encontrado.</p>}
          <div className="grid gap-2 sm:grid-cols-2">
            {catalog.data?.rows.map(p => {
              const checked = items.some(item => item.id === p.id);
              return (
                <label key={p.id}>
                  <input type="checkbox" checked={checked} disabled={!checked && items.length >= 1000}
                    onChange={() => {
                      clear();
                      choose(checked ? items.filter(item => item.id !== p.id) : [...items, { ...p, quantity: '1' }]);
                    }} /> {p.name} · {p.sku}
                </label>
              );
            })}
          </div>
          <div className="flex items-center gap-3">
            <Button variant="outline" disabled={!page} onClick={() => go(page - 1)}>Anterior</Button>
            Página {page + 1}
            <Button variant="outline" disabled={(page + 1) * 10 >= (catalog.data?.total ?? 0)} onClick={() => go(page + 1)}>Próxima</Button>
          </div>
          <strong className="block">{items.length} selecionados</strong>
          <div className="max-h-64 space-y-2 overflow-auto">
            {items.map(item => (
              <div key={item.id} className="flex flex-wrap items-center gap-3">
                <label className="flex flex-1 items-center justify-between gap-2">{item.name} · {item.sku}
                  <input aria-label={'Quantidade de ' + item.sku} className="w-28 rounded border p-2" inputMode="decimal" value={item.quantity}
                    onChange={e => { clear(); choose(items.map(x => x.id === item.id ? { ...x, quantity: e.target.value } : x)); }} />
                </label>
                <Button variant="outline" onClick={() => { clear(); choose(items.filter(x => x.id !== item.id)); }}>Remover</Button>
              </div>
            ))}
          </div>
        </>}
        <form onSubmit={submit} onChange={clear} className="flex flex-wrap items-end gap-3 rounded-xl border p-4">
          <label>Primeira competência<input type="date" name="from" className={field} required /></label>
          <label>Segunda competência<input type="date" name="to" className={field} required /></label>
          <label>Destino<select name="destination" className={field} required defaultValue="">
            <option value="" disabled>Selecione a UF</option>{states.map(s => <option key={s}>{s}</option>)}
          </select></label>
          <label>Destinatário<select name="recipient" className={field}>
            {Object.entries(recipients).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select></label>
          <Button type="submit">{run.isPending ? 'Calculando…' : 'Simular lote'}</Button>
        </form>
      </fieldset>
      {warning && <p role="alert">{warning}</p>}
      {run.error && <p role="alert">{problem(run.error)}</p>}
      {run.isSuccess && <Results key={run.data.revision} result={run.data} input={run.variables} path={path} />}
    </section>
  );
}
