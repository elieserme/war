import { useState } from 'react';
import { api, errorMessage } from '@/api/client';
import { useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { SefinStatus } from '../sales/sefin-status';
import { FiscalAlerts } from './fiscal-alerts';

const models: Record<string, string> = {
  '55': 'NF-e',
  '65': 'NFC-e',
  nfse: 'NFS-e',
};
const stages: Record<string, string> = {
  local: 'Simulação local',
  issue: 'Emissão',
  replacement: 'Substituição',
  correction: 'Correção',
  cancellation: 'Cancelamento',
};
const states: Record<string, string> = {
  pending: 'Pendente',
  lookup: 'Em consulta',
  sending: 'Em envio',
  review: 'Em revisão',
  rejected: 'Rejeição',
  cancelled: 'Cancelada',
  authorized: 'Autorizada',
  simulated: 'Autorização simulada',
  abandoned: 'Abandonada',
};
const deliveries: Record<string, string> = {
  failed: 'Falha de envio',
  accepted: 'Aceito pelo SMTP',
  pending: 'Na fila',
  retry: 'Nova tentativa agendada',
};
const filters: Record<string, string> = {
  all: 'Todos',
  pending: 'Pendências',
  overdue: 'Fila atrasada',
  repeated: 'Tentativas repetidas',
  mail_overdue: 'E-mails atrasados',
  mail_repeated: 'Falhas repetidas de e-mail',
  review: 'Em revisão',
  rejected: 'Rejeições',
  cancellation: 'Cancelamentos',
  cancelled: 'Canceladas',
  authorized: 'Autorizadas',
  mail: 'Com e-mail',
  mail_waiting: 'E-mail na fila',
  mail_failed: 'Falha de e-mail',
  mail_accepted: 'Aceite SMTP',
};
const problems: Record<string, string> = {
  invalid_response: 'Resposta incompatível',
  access_denied: 'Acesso negado',
  request_not_accepted: 'Pedido não aceito',
  certificate_required: 'Confira o certificado',
  issuer_state_mismatch: 'Confira a UF do emitente',
  lookup_limit: 'Limite de consultas',
  archive_mismatch: 'Arquivo divergente',
  exchange_failed: 'Falha de comunicação',
  archive_or_certificate: 'Confira o arquivo e o certificado',
};
type Row = {
  id: string;
  saleId: string;
  model: string;
  createdAt: string;
  stage: string;
  state: string;
  code?: string;
  mail?: string;
  dispatched: boolean;
  overdue?: boolean;
  repeated?: boolean;
  mailOverdue?: boolean;
  mailRepeated?: boolean;
};
type Result = { totals: Record<string, number>; items: Row[]; next?: string };
export function FiscalMonitor({
  base,
  scope,
  manage,
  dispatch,
  initialFilter = 'all',
}: {
  initialFilter?: string;
  base: string;
  scope: string;
  manage: boolean;
  dispatch: (id: string) => void;
}) {
  const [model, setModel] = useState('');
  const [filter, setFilter] = useState(initialFilter);
  const [pages, setPages] = useState<string[]>([]);
  const [selected, select] = useState('');
  const before = pages.at(-1);
  function reset() {
    setPages([]);
    select('');
    dispatch('');
  }
  const query = useQuery({
    queryKey: ['fiscal-next', scope, 'monitor', manage, model, filter, before],
    queryFn: () =>
      api.get<Result>(base + '/monitor', {
        model: model || undefined,
        filter: filter === 'all' ? undefined : filter,
        before,
      }),
    retry: false,
    refetchInterval: 60000,
  });
  const result = query.data;
  const next = result?.next;
  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="font-semibold">Monitoramento de documentos de venda</h2>
        <label>
          Modelo{' '}
          <select
            className="rounded-md border p-2"
            value={model}
            onChange={(e) => {
              reset();
              setModel(e.target.value);
            }}
          >
            <option value="">Todos os modelos</option>
            {Object.entries(models).map(([id, label]) => (
              <option key={id} value={id}>
                {label}
              </option>
            ))}
          </select>
        </label>
      </div>
      <p className="text-sm">
        Totais por documento visível. Cancelamentos e e-mails também aparecem na
        situação correspondente. Atualização automática a cada minuto.
      </p>
      {query.error ? (
        <p role="alert">{errorMessage(query.error)}</p>
      ) : !result ? (
        <p role="status">Consultando documentos…</p>
      ) : (
        <>
          <FiscalAlerts
            totals={result.totals}
            manage={manage}
            open={(id) => {
              reset();
              setFilter(id);
            }}
          />
          <div className="grid grid-cols-2 gap-2 md:grid-cols-4 xl:grid-cols-6">
            {Object.entries(filters).map(([id, label]) =>
              !manage && id.startsWith('mail') ? null : (
                <button
                  type="button"
                  key={id}
                  aria-pressed={filter === id}
                  className={
                    'rounded-lg border p-3 text-left text-sm ' +
                    (filter === id
                      ? 'border-primary bg-muted'
                      : 'hover:bg-muted')
                  }
                  onClick={() => {
                    reset();
                    setFilter(id);
                  }}
                >
                  {label}
                  <strong className="block text-xl tabular-nums">
                    {result.totals[id] ?? 0}
                  </strong>
                </button>
              ),
            )}
          </div>
          <div className="flex flex-wrap justify-between gap-2 text-sm">
            <strong>
              {filters[filter]} · Página {pages.length + 1}
            </strong>
            <span>
              {query.isFetching
                ? 'Atualizando…'
                : 'Atualizado às ' +
                  new Date(query.dataUpdatedAt).toLocaleTimeString('pt-BR')}
            </span>
          </div>
          {!result.items.length && <p>Nenhum documento nesta página.</p>}
          <ul className="divide-y rounded-lg border">
            {result.items.map((row) => {
              const expanded = selected === row.id;
              return (
                <li key={row.id} className="space-y-2 p-3">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div>
                      <strong>
                        {models[row.model]} · {stages[row.stage]} ·{' '}
                        {states[row.state] ?? row.state}
                      </strong>
                      {row.overdue && (
                        <p>Fila fiscal atrasada há pelo menos 15 minutos.</p>
                      )}
                      {row.repeated && (
                        <p>Três ou mais tentativas fiscais sem resolução.</p>
                      )}
                      {manage && row.mailOverdue && (
                        <p>Fila de e-mail atrasada há pelo menos 15 minutos.</p>
                      )}
                      {manage && row.mailRepeated && (
                        <p>Três ou mais falhas no envio do e-mail.</p>
                      )}
                      {row.code && (
                        <p>{problems[row.code] ?? 'Código ' + row.code}</p>
                      )}
                      <p className="break-all text-sm">Venda {row.saleId}</p>
                      <p className="text-sm">
                        Registro em{' '}
                        {new Date(row.createdAt).toLocaleString('pt-BR')}
                      </p>
                    </div>
                    {manage && row.mail && (
                      <span className="text-sm">
                        E-mail · {deliveries[row.mail]}
                      </span>
                    )}
                    <Button
                      type="button"
                      variant="outline"
                      aria-expanded={expanded}
                      onClick={() => {
                        dispatch('');
                        select(expanded ? '' : row.id);
                      }}
                    >
                      {expanded ? 'Fechar' : 'Detalhes'}
                    </Button>
                  </div>
                  {expanded && (
                    <div className="space-y-2 break-all">
                      <p>Documento {row.id}</p>
                      {row.dispatched && (
                        <Button type="button" onClick={() => dispatch(row.id)}>
                          Consultar transmissão
                        </Button>
                      )}
                      {row.model === 'nfse' && row.stage !== 'local' && (
                        <SefinStatus
                          base={base}
                          id={row.id}
                          status=""
                          issue={false}
                          manage={false}
                          showHistory={manage}
                          scope={['fiscal-next', scope]}
                          refresh={() => void query.refetch()}
                        />
                      )}
                    </div>
                  )}
                </li>
              );
            })}
          </ul>
          <div className="flex gap-2">
            {!!pages.length && (
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  select('');
                  dispatch('');
                  setPages(pages.slice(0, -1));
                }}
              >
                Página anterior
              </Button>
            )}
            {next && (
              <Button
                type="button"
                onClick={() => {
                  select('');
                  dispatch('');
                  setPages([...pages, next]);
                }}
              >
                Próxima página
              </Button>
            )}
          </div>
        </>
      )}
    </section>
  );
}
