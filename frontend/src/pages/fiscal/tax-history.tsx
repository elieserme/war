import { useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { api, errorMessage, rawRequest } from '@/api/client';
import { Button } from '@/components/ui/button';
import { date, field, recipients, taxes } from './tax-rule-view';
import { TaxResults, type TaxReport } from './tax-results';

type Snapshot = Extract<TaxReport, { components: unknown }> & {
  id: string;
  algorithm: string;
  gross: number;
  item: { name: string; sku: string; unit: string };
  variant: { sku: string };
  input: {
    destination: string;
    recipient: string;
    amounts: { quantity: number; unitPrice: number; discount: number; freight: number; other?: number };
  };
};
type Entry = { createdAt: string; snapshot: Snapshot };
type Filters = { q?: string; tax?: string; from?: string; to?: string };

const number = (n: number) => n.toLocaleString('pt-BR', { maximumFractionDigits: 4 });
const money = (n: number) => n.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL', maximumFractionDigits: 4 });

function Inputs({ entry }: { entry: Entry }) {
  const { item, variant, input, gross, algorithm, id } = entry.snapshot;
  const a = input.amounts;
  return (
    <div className="space-y-1 break-words">
      <strong>{item.name} · {item.sku} · {date(input.competence)}</strong>
      <p>Variação {variant.sku} · {recipients[input.recipient]} · Destino {input.destination}</p>
      <p>{number(a.quantity)} {item.unit} × {money(a.unitPrice)} · Bruto {money(gross)}</p>
      <p>Desconto {money(a.discount)} · Frete {money(a.freight)} · Outras despesas {money(a.other ?? 0)}</p>
      <p className="text-muted-foreground">{algorithm} · {id}</p>
    </div>
  );
}

function Comparison({ path, scope, first, last }: { path: string; scope: string; first: Entry; last: Entry }) {
  const url = path + '/' + first.snapshot.id + '/compare/' + last.snapshot.id;
  const query = useQuery({
    queryKey: ['fiscal-next', scope, url],
    queryFn: () => api.get<TaxReport>(url),
    retry: false,
  });
  return (
    <div className="space-y-3">
      <p>O segundo registro é comparado ao primeiro. Confira os itens e valores de entrada, que também podem ter mudado.</p>
      <div className="grid gap-3 md:grid-cols-2"><Inputs entry={first} /><Inputs entry={last} /></div>
      {query.isPending && <p>Comparando cálculos…</p>}
      {query.error && <p role="alert">{errorMessage(query.error)}</p>}
      {query.data && <TaxResults report={query.data} />}
    </div>
  );
}

function Memory({ path, entry }: { path: string; entry: Entry }) {
  const id = entry.snapshot.id;
  const download = useMutation({
    mutationFn: async (format: string) => {
      const response = await rawRequest(path + '/' + id + '/export', { query: { format } });
      const url = URL.createObjectURL(await response.blob());
      const link = document.createElement('a');
      link.href = url;
      link.download = 'simulacao-' + id + '.' + format;
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 30000);
    },
  });
  return (
    <details className="min-w-0 space-y-3">
      <summary className="cursor-pointer font-medium">Memória de cálculo · {entry.snapshot.item.sku}</summary>
      <Inputs entry={entry} />
      <TaxResults report={entry.snapshot} />
      <div className="flex gap-2">
        <Button disabled={download.isPending} variant="outline" onClick={() => download.mutate('pdf')}>Baixar PDF</Button>
        <Button disabled={download.isPending} variant="outline" onClick={() => download.mutate('xlsx')}>Baixar Excel</Button>
      </div>
      {download.error && <p role="alert">{errorMessage(download.error)}</p>}
    </details>
  );
}

export function TaxHistory({ base, scope }: { base: string; scope: string }) {
  const path = base + '/tax/calculations';
  const [filters, apply] = useState<Filters>({});
  const [page, go] = useState(0);
  const [selected, select] = useState<Entry[]>([]);
  const [warning, warn] = useState('');
  const query = useQuery({
    queryKey: ['fiscal-next', scope, 'tax-history', filters, page],
    queryFn: () => api.get<{ items: Entry[]; more: boolean }>(path, { ...filters, page }),
    retry: false,
  });
  function filter(values: Filters) {
    warn('');
    apply(values);
    go(0);
  }
  return (
    <section className="space-y-4 text-sm">
      <h2 className="text-base font-semibold">Histórico de simulações</h2>
      <p>Os valores refletem o cadastro e as regras da gravação. Selecione dois registros para comparar, inclusive em páginas diferentes.</p>
      <form className="flex flex-wrap items-end gap-3" onReset={() => filter({})} onSubmit={event => {
        event.preventDefault();
        const form = new FormData(event.currentTarget);
        const read = (key: string) => String(form.get(key) ?? '').trim() || undefined;
        const from = read('from');
        const to = read('to');
        if (from && to && from > to) return warn('O início deve ser anterior ou igual ao fim.');
        filter({ from, to, q: read('q'), tax: read('tax') });
      }}>
        <label>Nome ou SKU<input className={field} name="q" maxLength={150} /></label>
        <label>Competência de<input className={field} type="date" name="from" /></label>
        <label>Até<input className={field} type="date" name="to" /></label>
        <label>Tributo<select className={field} name="tax">
          <option value="">Todos</option>
          {Object.entries(taxes).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
        </select></label>
        <Button type="submit">Filtrar</Button>
        <Button type="reset" variant="outline">Limpar filtros</Button>
      </form>
      {warning && <p role="alert">{warning}</p>}
      {selected.length > 0 && (
        <section className="space-y-3 rounded-lg border p-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <strong>{selected.length === 1 ? 'Primeiro cálculo selecionado' : 'Comparação dos cálculos gravados'}</strong>
            <Button variant="outline" onClick={() => select([])}>Limpar seleção</Button>
          </div>
          {selected.length === 1 ? <Inputs entry={selected[0]} /> :
            <Comparison path={path} scope={scope} first={selected[0]} last={selected[1]} />}
        </section>
      )}
      {query.isPending && <p>Consultando histórico…</p>}
      {query.error && <p role="alert">{errorMessage(query.error)}</p>}
      {query.data?.items.length === 0 && <p>Nenhum cálculo encontrado.</p>}
      {query.data?.items.map(entry => {
        const s = entry.snapshot;
        const checked = selected.some(x => x.snapshot.id === s.id);
        return (
          <article key={s.id} className="space-y-3 rounded-xl border p-4">
            <label className="flex items-center gap-2 font-medium">
              <input type="checkbox" checked={checked} disabled={!checked && selected.length === 2}
                onChange={() => select(checked ? selected.filter(x => x.snapshot.id !== s.id) : [...selected, entry])} />
              {s.item.name} · {date(s.input.competence)} · Bruto {money(s.gross)}
            </label>
            <p>{s.components.map(c => taxes[c.tax]).join(', ')} · Regra v{s.rule.version} · Gravado em {' '}
              {new Date(entry.createdAt).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo' })} (Brasília)</p>
            <Memory path={path} entry={entry} />
          </article>
        );
      })}
      <div className="flex items-center gap-3">
        <Button variant="outline" disabled={!page} onClick={() => go(page - 1)}>Anterior</Button>
        Página {page + 1}
        <Button variant="outline" disabled={!query.data?.more} onClick={() => go(page + 1)}>Próxima</Button>
      </div>
    </section>
  );
}
