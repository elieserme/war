import { useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { api, errorMessage, rawRequest } from '@/api/client';
import { Button } from '@/components/ui/button';
import { date, field } from './tax-rule-view';

type Day = {
  day: string; state: string; regime: string; enforce: boolean; total: number; regular: number;
  attention: number; critical: number; percent: number | null; opened: number | null; resolved: number | null;
  openedSkus: string[]; resolvedSkus: string[];
};

export function ComplianceHistory({ base, scope }: { base: string; scope: string }) {
  const [open, show] = useState(false);
  const [from, start] = useState('');
  const [to, end] = useState('');
  const path = base + '/tax/coverage/history';
  const history = useQuery({
    queryKey: ['fiscal-next', scope, 'compliance-history'],
    queryFn: () => api.get<Day[]>(path),
    enabled: open,
  });
  const days = history.data?.filter(x => (!from || x.day >= from) && (!to || x.day <= to)) ?? [];
  const first = days[0];
  const last = days[days.length - 1];
  const change = days.length > 1 && first.percent != null && last.percent != null &&
    days.every(x => x.state === first.state && x.regime === first.regime && x.enforce === first.enforce)
    ? last.percent - first.percent : null;
  const download = useMutation({
    mutationFn: async () => {
      const response = await rawRequest(path, { query: { from: first.day, to: last.day, excel: 'true' } });
      const link = document.createElement('a');
      link.href = URL.createObjectURL(await response.blob());
      link.download = 'conformidade.xlsx';
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    },
    retry: false,
  });
  return (
    <section className="space-y-3 rounded-xl border p-4">
      <Button type="button" variant="outline" aria-expanded={open} onClick={() => show(!open)}>Histórico de conformidade</Button>
      {open && <>
        <p>Vendas a consumidor final na UF do emitente. Até 90 medições diárias, independentes dos filtros de cobertura.</p>
        {history.isLoading && <p>Carregando histórico…</p>}
        {history.error && <p role="alert">{errorMessage(history.error)}</p>}
        <div className="flex flex-wrap items-end gap-3">
          <label>Data inicial<input type="date" className={field} value={from} onChange={e => start(e.target.value)} /></label>
          <label>Data final<input type="date" className={field} value={to} onChange={e => end(e.target.value)} /></label>
          <Button type="button" disabled={!days.length || download.isPending} onClick={() => download.mutate()}>Exportar histórico (.xlsx)</Button>
        </div>
        {download.error && <p role="alert">{errorMessage(download.error)}</p>}
        {from && to && from > to ? <p role="alert">A data inicial deve preceder ou coincidir com a final.</p>
          : history.data && !days.length && <p>Sem medições no intervalo.</p>}
        {!!days.length && <>
          {change != null ? <p className="font-semibold">Variação de regulares entre {date(first.day)} e {date(last.day)} · {change.toLocaleString('pt-BR', {
            signDisplay: 'exceptZero', maximumFractionDigits: 2,
          })} p.p.</p> : <p>A comparação exige duas medições com produtos e o mesmo cenário fiscal.</p>}
          <p className="text-sm">Novos e resolvidos comparam cada medição à anterior, inclusive fora do intervalo.
            Produtos que saem do catálogo não contam como resolvidos. Expanda as contagens para ver até 20 SKUs.</p>
          <div className="max-h-96 overflow-auto">
            <table className="w-full whitespace-nowrap text-left text-sm">
              <thead className="sticky top-0 bg-muted"><tr>
                {['Data', 'UF / regime', 'Referências', 'Total', 'Regulares', 'Atenção', 'Críticos', 'Novos críticos', 'Resolvidos'].map(h =>
                  <th className="p-2" key={h}>{h}</th>)}
              </tr></thead>
              <tbody>{days.slice().reverse().map(x => <tr key={x.day} className="border-b">
                <td className="p-2">{date(x.day)}</td><td>{x.state} / {x.regime}</td><td>{x.enforce ? 'Ativas' : 'Desativadas'}</td>
                <td>{x.total}</td><td>{x.regular} · {x.percent == null ? '—' : x.percent.toLocaleString('pt-BR') + '%'}
                  {x.percent != null && <progress className="block w-24" aria-label={'Regulares em ' + date(x.day)} value={x.percent} max={100} />}</td>
                <td>{x.attention}</td><td>{x.critical}</td>
                {(['opened', 'resolved'] as const).map(key => <td key={key}>{x[key]
                  ? <details><summary>{x[key]}</summary>{(key === 'opened' ? x.openedSkus : x.resolvedSkus).join(', ')}</details>
                  : x[key] ?? '—'}</td>)}
              </tr>)}</tbody>
            </table>
          </div>
        </>}
      </>}
    </section>
  );
}
