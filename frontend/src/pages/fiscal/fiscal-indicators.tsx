import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';

const labels = {
  total: 'Documentos',
  authorized: 'Autorizados',
  rejected: 'Rejeitados',
  review: 'Em revisão',
  overdue: 'Em atraso',
};
type Metric = keyof typeof labels;
type Day = Record<Metric, number> & { day: string };
type Report = { asOf: string; series: Day[] };
const metrics = Object.keys(labels) as Metric[];
const timeZone = 'America/Sao_Paulo';

function initialPeriod() {
  const to = new Date().toLocaleDateString('sv-SE', { timeZone });
  const start = new Date(to + 'T00:00:00Z');
  start.setUTCDate(start.getUTCDate() - 6);
  return { from: start.toISOString().slice(0, 10), to };
}

export function FiscalIndicators({ base, scope, allSales }: {
  base: string;
  scope: string;
  allSales: boolean;
}) {
  const [period, setPeriod] = useState(initialPeriod);
  const [model, setModel] = useState('');
  const [metric, setMetric] = useState<Metric>('total');
  const { from, to } = period;
  const span = (Date.parse(to) - Date.parse(from)) / 86400000;
  const valid = span >= 0 && span < 90 && from >= '2000-01-01' && to <= '9998-12-31';
  const query = useQuery({
    queryKey: ['fiscal-next', scope, 'indicators', allSales, from, to, model],
    queryFn: () => api.get<Report>(base + '/indicators', {
      from, to, model: model || undefined,
    }),
    enabled: valid,
    retry: false,
    refetchInterval: 60000,
  });
  const rows = query.data?.series ?? [];
  const max = Math.max(1, ...rows.map(row => row[metric]));
  const sum = (key: Metric) => rows.reduce((n, row) => n + row[key], 0);
  return (
    <section className="space-y-4">
      <h2 className="font-semibold">Indicadores fiscais de vendas</h2>
      <p className="text-sm text-muted-foreground">
        {allSales ? 'Vendas do estabelecimento.' : 'Somente suas vendas.'}{' '}
        Situação atual por data de criação em Brasília. Um documento em atraso pode aparecer em outra categoria.
      </p>
      <div className="flex flex-wrap items-end gap-3">
        <label>De <input type="date" className="rounded border p-2" value={from}
          onChange={e => setPeriod({ ...period, from: e.target.value })} /></label>
        <label>Até <input type="date" className="rounded border p-2" value={to}
          onChange={e => setPeriod({ ...period, to: e.target.value })} /></label>
        <label>Modelo <select className="rounded border p-2" value={model} onChange={e => setModel(e.target.value)}>
          <option value="">Todos os modelos</option>
          <option value="55">NF-e</option>
          <option value="65">NFC-e</option>
          <option value="nfse">NFS-e</option>
        </select></label>
        <Button variant="outline" disabled={!valid || query.isFetching} onClick={() => void query.refetch()}>Atualizar</Button>
      </div>
      {!valid ? <p role="alert">Selecione um intervalo de 1 a 90 dias a partir de 2000.</p>
        : query.error ? <p role="alert">{errorMessage(query.error)}</p>
        : !query.data ? <p>Consultando indicadores…</p>
        : !sum('total') ? <p>Nenhum documento de venda no período.</p>
        : <>
          <div className="grid grid-cols-2 gap-2 sm:grid-cols-5">
            {metrics.map(key => (
              <button type="button" key={key} aria-pressed={key === metric}
                className="rounded-lg border p-3 text-left text-sm aria-pressed:border-primary aria-pressed:bg-muted"
                onClick={() => setMetric(key)}>
                {labels[key]} <strong className="block text-xl tabular-nums">{sum(key)}</strong>
              </button>
            ))}
          </div>
          <figure className="rounded-xl border p-4">
            <figcaption className="mb-4 font-medium">{labels[metric]} por dia de criação</figcaption>
            <div className="max-h-96 space-y-2 overflow-auto text-sm tabular-nums">
              {rows.map(row => (
                <div key={row.day} className="flex items-center gap-3">
                  <time dateTime={row.day}>{row.day.split('-').reverse().join('/')}</time>
                  <div aria-hidden="true" className="h-3 flex-1 rounded bg-muted">
                    <div className="h-full rounded bg-primary" style={{ width: (100 * row[metric]) / max + '%' }} />
                  </div>
                  <strong className="min-w-10 text-right">{row[metric]}</strong>
                </div>
              ))}
            </div>
          </figure>
          <p className="text-sm text-muted-foreground">Consulta em {new Date(query.data.asOf).toLocaleString('pt-BR', { timeZone })}</p>
        </>}
    </section>
  );
}
