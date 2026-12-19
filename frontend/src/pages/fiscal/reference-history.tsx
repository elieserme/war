import { useQuery } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';

type Event = {
  kind: 'saved' | 'checked' | 'unavailable'; at: string; revision: number;
  added: number; changed: number; missing: number; expiringCest: number; productCount: number; skus: string[];
};

function summary(event: Event) {
  if (event.kind === 'saved') return 'Cadastro atualizado';
  const ncm = event.kind === 'unavailable' ? 'Falha na consulta NCM. Nova tentativa prevista em uma hora.'
    : 'NCM · ' + event.added + ' inclusões, ' + event.changed + ' alterações, ' + event.missing + ' ausências';
  return ncm + ' · ' + event.expiringCest + ' vínculos CEST vencidos ou a vencer em 30 dias · ' +
    event.productCount + ' produtos para conferir';
}

export function ReferenceHistory({ scope, path, revision }: { scope: string; path: string; revision: number }) {
  const history = useQuery({
    queryKey: ['fiscal-next', scope, 'reference-history', revision],
    queryFn: () => api.get<Event[]>(path + '/history'),
    refetchInterval: 300000,
  });
  if (history.error) return <p role="alert">{errorMessage(history.error)}</p>;
  if (!Array.isArray(history.data)) return null;
  const latest = history.data.find(item => item.kind !== 'saved');
  return (
    <div className="space-y-2 rounded border p-3">
      <strong>Monitoramento das referências</strong>
      {latest ? <>
        <p role="status">{summary(latest)}</p>
        <p>Última verificação em {new Date(latest.at).toLocaleString('pt-BR')} · revisão {latest.revision}</p>
        {latest.revision !== revision && <p>O cadastro mudou desde esta verificação.</p>}
        {!!latest.skus.length && <p>Produtos (até 20 SKUs) · {latest.skus.join(', ')}</p>}
        {!!latest.missing && <p>Confirme as ausências na fonte antes de encerrar vigências.</p>}
      </> : <p>Sem verificações registradas.</p>}
      <details>
        <summary>Histórico de verificações e atualizações</summary>
        <ol className="max-h-64 overflow-auto">{history.data.map((event, index) =>
          <li key={index}>{new Date(event.at).toLocaleString('pt-BR')} · revisão {event.revision} · {summary(event)}</li>
        )}</ol>
      </details>
    </div>
  );
}
