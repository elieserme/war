import { ComplianceHistory } from './compliance-history';
import { CompliancePanel, levels, referenceLabels, type Compliance } from './compliance-panel';
import { TaxReferences } from './tax-references';
import { ClassificationExcel } from './classification-excel';
import type { ImportedProduct } from './classification-batch';
import { ClassificationBatch, type BatchProduct } from './classification-batch';
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { CoverageCorrection, type Correction } from './coverage-correction';
import { date, field, recipients, type Issuer, type Rule } from './tax-rule-view';

const statuses = {
  ncm: 'NCM ausente ou inválido',
  cest: 'Formato do CEST inválido',
  different_cest: 'CEST diferente da regra',
  origin: 'Origem inválida',
  unit: 'Unidade indisponível',
  variant: 'Sem variação padrão ativa',
  missing: 'Sem regra',
  expired: 'Regra vencida',
  gap: 'Lacuna de vigência',
  future: 'Regra futura',
  covered: 'Coberto',
};
const states = 'AC AL AP AM BA CE DF ES GO MA MT MS MG PA PB PR PE PI RJ RN RS RO RR SC SP SE TO'.split(' ');
type Item = {
  reference?: keyof typeof referenceLabels | null; level?: keyof typeof levels;
  version: number; expiresOn?: string; latestId?: string;
  id: string; name: string; sku: string; ncm?: string; cest?: string; origin: number;
  status: keyof typeof statuses; missingFrom?: string; missingThrough?: string; nextStart?: string;
};
type Report = {
  compliance?: Compliance;
  issuer: Issuer; expiring: number; rules: Rule[];
  total: number; covered: number; percent: number | null;
  counts: Record<string, number>; matched: number; items: Item[]; more: boolean;
};
type Filter = { from: string; to: string; destination: string; recipient: string; q?: string; status?: string };

function Guidance({ item }: { item: Item }) {
  switch (item.status) {
    case 'covered': return item.expiresOn
      ? <>Sem cobertura a partir de {date(item.expiresOn)}{item.nextStart && ' · Retorno em ' + date(item.nextStart)}</>
      : <>Período integral</>;
    case 'different_cest': return <>Confira o CEST do cadastro e o das regras para este NCM e origem.</>;
    case 'missing': return <>Confira a classificação e cadastre uma regra para o cenário.</>;
    case 'expired':
    case 'gap':
    case 'future':
      return <>
        {item.missingFrom && item.missingThrough && <p>Sem cobertura de {date(item.missingFrom)} a {date(item.missingThrough)}</p>}
        {item.nextStart && <p>Próximo início em {date(item.nextStart)}</p>}
      </>;
    default: return <>Revise o cadastro do produto.</>;
  }
}

export function TaxCoverage({ base, scope, manage, update }: {
  base: string; scope: string; manage?: boolean; update?: boolean;
}) {
  const form = useRef<HTMLFormElement>(null);
  const cache = useQueryClient();
  const [correction, edit] = useState<Correction>();
  const [selection, select] = useState<BatchProduct[]>([]);
  const [imported, setImported] = useState<ImportedProduct[]>();
  const [batch, editBatch] = useState(false);
  const [message, notify] = useState('');
  const today = new Date().toLocaleDateString('sv-SE', { timeZone: 'America/Sao_Paulo' });
  const [filter, apply] = useState<Filter>();
  const [page, go] = useState(0);
  const [warning, warn] = useState('');
  const query = useQuery({
    queryKey: ['fiscal-next', scope, 'tax-coverage', filter, page],
    enabled: !!filter,
    queryFn: () => api.get<Report>(base + '/tax/coverage', { ...filter, page }),
    retry: false,
    staleTime: 0,
  });
  const report = query.data;
  const selected = new Set(selection.map(p => p.id));
  const available = report?.items.filter(item => !selected.has(item.id)) ?? [];
  function finish(message?: string, reset = false) {
    edit(undefined);
    editBatch(false);
    setImported(undefined);
    notify(message ?? '');
    if (message || reset) {
      select([]);
      go(0);
    }
    void cache.invalidateQueries({ queryKey: ['fiscal-next', scope] });
  }
  function actions(item: Item, criteria: Filter, data: Report) {
    const previous = data.rules?.find(rule => rule.id === item.latestId);
    const create = ['missing', 'different_cest'].includes(item.status);
    const start = item.expiresOn ?? item.missingFrom ?? criteria.from;
    const seed = { ...data.issuer, operation: 'sale', destination: criteria.destination, recipient: criteria.recipient,
      classification: item.ncm ?? '', origin: item.origin, cest: item.cest ?? null, municipality: null };
    return (
      <div className="flex flex-wrap gap-2">
        {update && <Button variant="outline" onClick={() => edit({ item })}>Corrigir classificação</Button>}
        {manage && (create || previous) &&
          <Button onClick={() => edit({ item, rule: { seed, start, previous } })}>
            {previous ? 'Renovar regra' : 'Criar regra'}
          </Button>}
        {manage && item.nextStart && <p>Existe uma versão futura. Não é possível inserir uma versão anterior a ela.</p>}
      </div>
    );
  }
  return (
    <section className="space-y-4 text-sm">
      <h2 className="text-base font-semibold">Cobertura tributária do catálogo</h2>
      <p>Verifique as regras de venda dos produtos ativos da empresa para este estabelecimento. A análise usa as regras e referências cadastradas no estabelecimento.</p>
      {correction && <CoverageCorrection base={base} correction={correction} close={finish} />}
      {batch && update && <ClassificationBatch base={base} products={imported ?? selection} imported={imported} close={finish} />}
      <div hidden={!!correction || (batch && !!update)} className="space-y-4">
      {!batch && !correction && <ComplianceHistory key={scope} base={base} scope={scope} />}
      {!batch && !correction && <TaxReferences key={scope} base={base} manage={!!manage} scope={scope} today={today} />}
      {update && !batch && !correction && <ClassificationExcel base={base} products={selection}
        review={rows => { setImported(rows); editBatch(true); }} />}
      {message && <p role="status">{message}</p>}
      <form ref={form} className="grid items-end gap-3 rounded-xl border p-4 sm:grid-cols-2 lg:grid-cols-4"
        onChange={() => { apply(undefined); warn(''); notify(''); }}
        onSubmit={event => {
          event.preventDefault();
          const data = new FormData(event.currentTarget);
          const read = (key: string) => String(data.get(key) ?? '').trim();
          const from = read('from');
          const to = read('to');
          if (to < from || Date.parse(to) - Date.parse(from) >= 366 * 86400000) {
            warn('Escolha um intervalo de 1 a 366 dias.');
            return;
          }
          warn('');
          if (filter && page === 0) void query.refetch();
          go(0);
          apply({ from, to, destination: read('destination'), recipient: read('recipient'),
            q: read('q') || undefined, status: read('status') || undefined });
        }}>
        <label>De<input type="date" className={field} name="from" defaultValue={today} required /></label>
        <label>Até<input type="date" className={field} name="to" defaultValue={today} required /></label>
        <label>UF de destino<select className={field} name="destination" required defaultValue="">
          <option disabled value="">Selecione a UF</option>
          {states.map(s => <option key={s}>{s}</option>)}
        </select></label>
        <label>Destinatário<select className={field} name="recipient">
          {Object.entries(recipients).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
        </select></label>
        <label className="lg:col-span-2">Nome, SKU, NCM ou CEST<input className={field} name="q" maxLength={150} /></label>
        <label>Situação<select className={field} name="status">
          <option value="">Todas</option>
          <option value="pending">Pendências de cobertura</option>
          {Object.entries(levels).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          <option value="reference_issue">Pendências de referência</option>
          <option value="reference_expired">Referências vencidas</option>
          <option value="expiring">Cobertura termina em até 30 dias</option>
          {Object.entries(statuses).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
        </select></label>
        <Button type="submit" disabled={query.isFetching}>{query.isFetching ? 'Analisando…' : 'Verificar cobertura'}</Button>
      </form>
      {update && (selection.length > 0 || !!report?.items.length) && (
        <div className="flex flex-wrap items-center gap-2">
          <strong>{selection.length} de 100 selecionados</strong>
          <Button variant="outline" disabled={!available.length || selection.length + available.length > 100}
            onClick={() => select([...selection, ...available])}>Selecionar página</Button>
          <Button variant="outline" disabled={!selection.length} onClick={() => select([])}>Limpar seleção</Button>
          <Button disabled={!selection.length} onClick={() => editBatch(true)}>Corrigir em lote</Button>
          <p className="w-full text-muted-foreground">A seleção inclui outras páginas e permanece ao trocar os filtros. Confira todos os itens na revisão.</p>
        </div>
      )}
      {warning && <p role="alert">{warning}</p>}
      {query.error && <p role="alert">{query.error instanceof ApiError && query.error.code === 'issuer_required'
        ? 'Cadastre o emitente antes de consultar a cobertura.' : errorMessage(query.error)}</p>}
      {filter && report && (report.total === 0 ? <p role="status">Nenhum produto ativo no catálogo.</p> : <>
        {report.compliance && <CompliancePanel data={report.compliance} total={report.total} day={date(filter.to)}
          current={filter.status} choose={status => {
            const fields = form.current?.elements;
            if (!fields) return;
            (fields.namedItem('status') as HTMLSelectElement).value = status;
            (fields.namedItem('q') as HTMLInputElement).value = '';
            go(0);
            apply({ ...filter, status, q: undefined });
          }} />}
        <h3 className="font-semibold">Cobertura das regras de venda</h3>
        <div className="grid gap-3 sm:grid-cols-3" role="status">
          <div className="rounded-xl border p-4">Cobertura integral
            <strong className="block text-2xl">{report.percent?.toLocaleString('pt-BR', { maximumFractionDigits: 2 })}%</strong>
            <progress className="w-full" aria-label="Produtos cobertos" value={report.covered} max={report.total} />
          </div>
          <div className="rounded-xl border p-4">Produtos cobertos<strong className="block text-2xl">{report.covered} de {report.total}</strong></div>
          <div className="rounded-xl border p-4">Pendências de cobertura<strong className="block text-2xl">{report.total - report.covered}</strong></div>
        </div>
        {report.expiring > 0 && <p className="rounded-lg border border-amber-500 p-3">
          Produtos que perdem cobertura nos 30 dias após o período consultado · {report.expiring}
        </p>}
        <p>O resumo considera todo o catálogo. A lista mostra a primeira pendência por produto e o primeiro intervalo descoberto no período.</p>
        <ul className="flex flex-wrap gap-2">
          {Object.entries(statuses).filter(([key]) => report.counts[key]).map(([key, label]) => (
            <li className="rounded-md bg-muted px-3 py-1" key={key}>{label} · {report.counts[key]}</li>
          ))}
        </ul>
        <h3 className="font-medium">{report.matched} resultados na lista</h3>
        {report.matched > 0 && <div className="overflow-x-auto rounded-xl border">
          <table className="w-full text-left [&_th]:p-3 [&_td]:p-3">
            <thead className="bg-muted"><tr><th>Produto</th><th>Classificação</th><th>Situação</th><th>Diagnóstico</th>{(manage || update) && <th>Ações</th>}</tr></thead>
            <tbody className="divide-y">{report.items.map(item => (
              <tr key={item.id}>
                <th scope="row">
                  {update && <input type="checkbox" aria-label={'Selecionar ' + item.sku}
                    checked={selected.has(item.id)} disabled={!selected.has(item.id) && selection.length >= 100}
                    onChange={() => select(selected.has(item.id) ? selection.filter(p => p.id !== item.id) : [...selection, item])} />}
                  {' '}{item.name} · {item.sku}
                </th>
                <td>NCM {item.ncm || '—'} · CEST {item.cest || '—'} · Origem {item.origin}</td>
                <td>{statuses[item.status]}
                  {item.reference && <p className="font-semibold text-red-700 dark:text-red-300">{referenceLabels[item.reference]}</p>}
                </td><td><Guidance item={item} /></td>
                {(manage || update) && <td>{actions(item, filter, report)}</td>}
              </tr>
            ))}</tbody>
          </table>
        </div>}
        {(page > 0 || report.more) && <div className="flex items-center gap-3">
          <Button disabled={!page} variant="outline" onClick={() => go(page - 1)}>Anterior</Button>
          Página {page + 1}
          <Button disabled={!report.more} variant="outline" onClick={() => go(page + 1)}>Próxima</Button>
        </div>}
      </>)}
      {filter && query.isPending && <p>Consultando produtos e regras…</p>}
      </div>
    </section>
  );
}
