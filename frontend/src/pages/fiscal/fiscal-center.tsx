import { TaxCoverage } from './tax-coverage';
import { TaxBatch } from './tax-batch';
import { TaxHistory } from './tax-history';
import { TaxRules } from './tax-rules';
import { TaxSimulator } from './tax-simulator';
import { FiscalIndicators } from './fiscal-indicators';
import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useStore } from '@/providers/store-provider';
import { Button } from '@/components/ui/button';
import { AlertHistory } from './alert-history';
import { AlertSettings } from './alert-settings';
import { CenterAlerts } from './fiscal-alerts';
import { Confirmation, type Command } from './fiscal-confirmation';
import { FiscalMonitor } from './fiscal-monitor';
import { eligible, validity, type Series, type Slot } from './fiscal-next';
import { downloadXml, Receipt, receipt } from './fiscal-receipt';

type Profile = { issuer?: { regime: string; state: string }; certificate?: { validUntil: string }; series: Series[] };
type Doc = {
  id: string;
  model: string;
  status: string;
  createdAt: string;
  digest?: string | null;
  saleId: string;
  series?: number;
  number?: number;
};
type Job = {
  documentId: string;
  authorizer: string;
  status: string;
  protocol?: string;
  code?: string;
  cancelStatus?: string;
  cancelCode?: string;
  cancelProtocol?: string;
  accessKey: string;
  canRecheck: boolean;
};
type Issue = Pick<Job, 'documentId' | 'accessKey' | 'status' | 'canRecheck'> & {
  saleId: string;
  code: string | null;
  attempts: number;
  cancelStatus: string | null;
  cancelCode: string | null;
  cancelAttempts: number;
};
type Device = {
  id: string;
  name: string;
  platform: string;
  pending: number;
  lastSeenAt?: string;
  revokedAt?: string;
};
const labels: Record<string, string> = {
  pending: 'Pendente',
  requested: 'Solicitada',
  authorized: 'Autorizada',
  cancelled: 'Cancelada',
  lookup: 'Em consulta',
  review: 'Em revisão',
  rejected: 'Rejeitada',
  reserved: 'Reservado',
  abandoned: 'Abandonado',
  missing: 'Sem reserva',
  awaiting_terminal: 'Aguardando terminal',
  invalidated: 'Inutilizado',
  validated: 'Validado',
  nfse_cancel_pending: 'Cancelamento na fila',
  nfse_cancel_lookup: 'Consultando cancelamento',
  nfse_cancel_review: 'Cancelamento em revisão',
  nfse_cancelled: 'NFS-e cancelada em produção restrita',
  nfse_replace_pending: 'Substituição na fila',
  nfse_replace_lookup: 'Consultando a DPS substituta',
  nfse_replace_review: 'Substituição em revisão',
  nfse_link_pending: 'Aguardando evento de substituição',
  nfse_link_lookup: 'Consultando vínculo entre as notas',
  nfse_link_review: 'Vínculo entre as notas em revisão',
  nfse_pending: 'NFS-e na fila',
  nfse_lookup: 'Consultando DPS',
  nfse_review: 'NFS-e em revisão',
  nfse_authorized: 'NFS-e autorizada em produção restrita',
  dps_signed: 'DPS assinada localmente',
  sending: 'Em envio',
  signed: 'Assinado',
  draft: 'Rascunho',
};
const status = (s: string) => labels[s] ?? s;
const tabs = [
  'Documentos',
  'Pendências NFC-e SP',
  'Numeração NFC-e',
  'Meus dispositivos',
  'Monitoramento',
  'Notificações',
  'Histórico de alertas',
  'Indicadores',
  'Simulador tributário',
  'Regras tributárias',
  'Histórico de simulações',
  'Simulação em lote',
  'Cobertura tributária',
];
function useRead<T>(scope: string, path: string, enabled = true) {
  return useQuery({
    queryKey: ['fiscal-next', scope, path],
    enabled,
    retry: false,
    refetchInterval: 60000,
    queryFn: () => api.get<T>(path),
  });
}
export function FiscalCenter() {
  const { storeId } = useStore();
  const { company, user } = useAuth();
  if (!storeId || !company || !user)
    return <p>Selecione um estabelecimento para consultar a Central Fiscal.</p>;
  const scope = [company.id, user.id, storeId].join('/');
  return (
    <Center
      key={scope}
      scope={scope}
      base={'/fiscal/establishments/' + storeId}
    />
  );
}
function Center({ scope, base }: { scope: string; base: string }) {
  const { can } = useAuth();
  const cache = useQueryClient();
  const [tab, change] = useState(0);
  const [initialFilter, startWith] = useState('all');
  const [selected, select] = useState('');
  const [seriesId, setSeries] = useState('');
  const [after, page] = useState('');
  const [command, setCommand] = useState<Command>();
  const [notice, notify] = useState('');
  const [preview, show] = useState<Awaited<ReturnType<typeof receipt>>>();
  const refresh = () =>
    cache.invalidateQueries({ queryKey: ['fiscal-next', scope] });
  const manage = can('fiscal.manage');
  const simulate = can('fiscal.read') && can('products.read');
  const settings =
    manage && can('sales.read') && can('sales.view_all') && can('fiscal.read');
  const docsPath = base + '/simulation/documents';
  const dispatch = base + '/homologation/dispatches/' + selected;
  const profile = useRead<Profile>(scope, base);
  const docs = useRead<Doc[]>(scope, docsPath, tab === 0);
  const cursor = after ? '?after=' + encodeURIComponent(after) : '';
  const issues = useRead<{ items: Issue[]; next: string | null }>(
    scope,
    base + '/homologation/nfce/issues' + cursor,
    tab === 1,
  );
  const series =
    profile.data?.series.filter(
      (s) => s.model === 65 && s.environment === 'homologation',
    ) ?? [];
  const current = series.find((s) => s.id === seriesId) ?? series[0];
  const numbers = base + '/series/' + current?.id;
  const gaps = useRead<{ items: Slot[]; next: number | null; lastNumber: number }>(
    scope,
    numbers + '/gaps' + cursor,
    tab === 2 && !!current,
  );
  const devices = useRead<Device[]>(scope, '/sync/devices', tab === 3);
  const detail = useQuery({
    queryKey: ['fiscal-next', scope, dispatch],
    enabled: !!selected,
    retry: false,
    refetchInterval: 30000,
    queryFn: async () => {
      try {
        return await api.get<Job>(dispatch);
      } catch (e) {
        if (e instanceof ApiError && e.status === 404) return null;
        throw e;
      }
    },
  });
  const job = detail.data;
  const expiry = profile.data?.certificate?.validUntil;
  // Re-evaluate expiry after each successful poll even when the profile is unchanged.
  const checkedAt = profile.dataUpdatedAt;
  const remaining = expiry ? Date.parse(expiry) - checkedAt : NaN;
  const warn =
    profile.data && (!Number.isFinite(remaining) || remaining <= 30 * 86400000);
  const active = [docs, issues, gaps, devices][tab];
  const next =
    tab === 1 ? issues.data?.next : tab === 2 ? gaps.data?.next : null;
  const file = useMutation({
    mutationFn: async (id: string) => {
      if (id === 'print' && job) {
        const r = await api.get<{ signedXml: string; protocol: string }>(
          dispatch + '/receipt',
        );
        show(await receipt(r.signedXml, r.protocol, job.accessKey));
      } else {
        await downloadXml(docsPath, id);
      }
    },
  });
  function reset() {
    select('');
    setCommand(undefined);
    notify('');
    file.reset();
  }
  return (
    <main className="space-y-5 p-5">
      <header className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-xl font-semibold">Central Fiscal</h1>
          <p>Homologação · Sem valor fiscal</p>
        </div>
        <strong
          role="status"
          className={warn ? 'rounded-lg border border-amber-600 px-3 py-2' : ''}
        >
          {profile.data
            ? validity(expiry, checkedAt)
            : 'A1 · ' +
              (profile.error ? errorMessage(profile.error) : 'Consultando…')}
        </strong>
        <Button onClick={() => void refresh()}>Atualizar</Button>
      </header>
      {tab !== 4 && can('sales.read') && (
        <CenterAlerts
          base={base}
          scope={scope}
          manage={manage}
          disabled={!!command || file.isPending}
          open={(filter) => {
            reset();
            page('');
            startWith(filter);
            change(4);
          }}
        />
      )}
      <nav className="flex flex-wrap gap-2">
        {tabs.map((t, i) =>
          ([9, 10].includes(i) && !can('fiscal.read')) || ([8, 11, 12].includes(i) && !simulate) || ([5, 6].includes(i) && !settings) || ([4, 7].includes(i) && !can('sales.read')) ? null : (
            <Button
              key={t}
              disabled={!!command || file.isPending}
              variant={tab === i ? 'default' : 'outline'}
              onClick={() => {
                reset();
                page('');
                startWith('all');
                change(i);
              }}
            >
              {t}
            </Button>
          ),
        )}
      </nav>
      {notice && <p role="status">{notice}</p>}
      {file.error && <p role="alert">{errorMessage(file.error)}</p>}
      {selected && (
        <section className="space-y-2 rounded-xl border p-4 break-all">
          <h2 className="font-semibold">Envio em homologação · {selected}</h2>
          {detail.error ? (
            <p role="alert">{errorMessage(detail.error)}</p>
          ) : job ? (
            <>
              <p>{job.accessKey}</p>
              <p>
                {status(job.status)} {job.code} · Protocolo{' '}
                {job.protocol ?? 'indisponível'}
              </p>
              {job.cancelStatus && (
                <p>
                  Cancelamento · {status(job.cancelStatus)} {job.cancelProtocol}
                </p>
              )}
              <div className="flex flex-wrap gap-2">
                {job.authorizer === 'SP65' &&
                  job.status === 'authorized' &&
                  !job.cancelStatus && (
                    <>
                      <Button
                        disabled={file.isPending}
                        onClick={() => file.mutate('print')}
                      >
                        Prévia DANFE NFC-e
                      </Button>
                      {manage && can('sales.cancel') && (
                        <Button
                          disabled={!!command}
                          onClick={() =>
                            setCommand({
                              label: 'Cancelar NFC-e ' + job.accessKey,
                              url: dispatch + '/cancellation',
                              cancel: true,
                            })
                          }
                        >
                          Cancelar NFC-e
                        </Button>
                      )}
                    </>
                  )}
                {manage && job.canRecheck && (
                  <Button
                    disabled={!!command}
                    onClick={() =>
                      setCommand({
                        label: 'Reconsultar ' + job.accessKey,
                        url: dispatch + '/recheck',
                      })
                    }
                  >
                    Reconsultar
                  </Button>
                )}
              </div>
            </>
          ) : detail.isPending ? (
            'Consultando…'
          ) : (
            'Sem envio localizado.'
          )}
        </section>
      )}
      {preview && <Receipt data={preview} close={() => show(undefined)} />}
      {command && (
        <Confirmation
          command={command}
          close={(done) => {
            setCommand(undefined);
            if (done) {
              notify(
                'Solicitação recebida. Acompanhe o resultado após a atualização.',
              );
              void refresh();
            }
          }}
        />
      )}
      {tab === 4 && can('sales.read') && (
        <FiscalMonitor
          initialFilter={initialFilter}
          scope={scope}
          base={base}
          manage={manage}
          dispatch={select}
        />
      )}
      {tab === 5 && settings && <AlertSettings base={base} scope={scope} />}
      {tab === 6 && settings && <AlertHistory base={base} scope={scope} />}
      {tab === 7 && can('sales.read') && (
        <FiscalIndicators base={base} scope={scope} allSales={can('sales.view_all')} />
      )}
      {tab === 8 && simulate && <TaxSimulator base={base} canSave={can('fiscal.issue')} />}
      {tab === 9 && can('fiscal.read') && (
        <TaxRules base={base} scope={scope} issuer={profile.data?.issuer} manage={manage} />
      )}
      {tab === 10 && can('fiscal.read') && <TaxHistory base={base} scope={scope} />}
      {tab === 11 && simulate && <TaxBatch base={base} scope={scope} />}
      {tab === 12 && simulate && <TaxCoverage base={base} scope={scope} manage={manage} update={can('products.update')} />}
      <fieldset
        hidden={tab >= 4}
        disabled={!!command || file.isPending}
        className="divide-y rounded-xl border px-4 [&>div]:flex [&>div]:flex-wrap [&>div]:items-center [&>div]:justify-between [&>div]:gap-2 [&>div]:py-3"
      >
        {tab === 0 && (
          <div>
            Últimos 100 documentos · A validação local não confirma autorização
            pela SEFAZ. Selecione um documento para consultar o envio.
          </div>
        )}
        {tab === 1 && (
          <div>
            Consultas, revisões, rejeições e cancelamentos em aberto. Notas
            validadas localmente ou aguardando o primeiro envio ficam fora da lista.
          </div>
        )}
        {tab === 2 && (
          <div>
            {current ? (
              <label>
                Série{' '}
                <select
                  value={current.id}
                  onChange={(e) => {
                    reset();
                    setSeries(e.target.value);
                    page('');
                  }}
                >
                  {series.map((s) => (
                    <option key={s.id} value={s.id}>
                      {s.series} · {s.terminalId ? 'Terminal' : 'Central'}
                    </option>
                  ))}
                </select>
              </label>
            ) : (
              'Sem série de homologação disponível.'
            )}
          </div>
        )}
        {tab === 2 && current && gaps.data && (
          <div>
            {gaps.data.lastNumber > Number(after) ? (
              <span>
                Números de {Number(after) + 1} a{' '}
                {gaps.data.next ?? gaps.data.lastNumber} · Último número registrado{' '}
                {gaps.data.lastNumber}
              </span>
            ) : (
              <span>Nenhum número registrado neste intervalo.</span>
            )}
            {current.terminalId && gaps.data.items.length > 0 && (
              <span>Confira se há notas na fila do terminal.</span>
            )}
          </div>
        )}
        {tab === 3 && (
          <div>
            Dispositivos da sua conta · O último contato não confirma conexão
            atual.
          </div>
        )}
        {active?.error ? (
          <div role="alert">{errorMessage(active.error)}</div>
        ) : active?.isLoading ? (
          <div>Consultando…</div>
        ) : null}
        {tab === 0 &&
          docs.data?.map((d) => (
            <div key={d.id}>
              <button
                className="text-left hover:underline"
                onClick={() => select(d.id)}
              >
                {d.model === '65' ? 'NFC-e' : d.model}
                {d.series != null && d.number != null &&
                  ` · Série ${d.series} · Nº ${d.number}`}
                {' · '}
                {d.status === 'validated' ? 'Validado localmente' : status(d.status)} ·{' '}
                {new Date(d.createdAt).toLocaleString('pt-BR')}
                <br />
                Venda {d.saleId}
              </button>
              {d.digest && (
                <Button variant="outline" onClick={() => file.mutate(d.id)}>
                  Baixar XML
                </Button>
              )}
            </div>
          ))}
        {tab === 1 &&
          issues.data?.items.map((j) => (
            <div key={j.documentId}>
              <button
                className="break-all text-left hover:underline"
                onClick={() => select(j.documentId)}
              >
                {j.accessKey} · {status(j.status)} {j.code} · Tentativas de envio e consulta: {j.attempts}
                {j.cancelStatus &&
                  ' · Cancelamento ' +
                    status(j.cancelStatus) +
                    ' ' +
                    (j.cancelCode ?? '') +
                    ' · Tentativas de cancelamento: ' +
                    j.cancelAttempts}
              </button>
            </div>
          ))}
        {tab === 2 &&
          current &&
          gaps.data?.items.map((g) => (
            <div key={g.number}>
              Nº {g.number} · {status(g.status)}
              {manage && eligible(current, g) && (
                <Button
                  onClick={() =>
                    setCommand({
                      url: numbers + '/invalidations',
                      slot: g,
                      label:
                        'Inutilizar nº ' +
                        g.number +
                        ' da série ' +
                        current.series +
                        ' (' +
                        g.year +
                        ')',
                    })
                  }
                >
                  Inutilizar
                </Button>
              )}
            </div>
          ))}
        {tab === 3 &&
          devices.data?.map((d) => (
            <div key={d.id}>
              {d.name} · {d.platform} ·{' '}
              {d.revokedAt ? 'Revogado' : d.pending + ' pendências'} ·{' '}
              {d.lastSeenAt
                ? new Date(d.lastSeenAt).toLocaleString('pt-BR')
                : 'Sem contato'}
            </div>
          ))}
        {tab === 1 && issues.data?.items.length === 0 && (
          <div>Nenhuma pendência de NFC-e nesta página.</div>
        )}
        {tab === 0 && docs.data?.length === 0 && (
          <div>Nenhum documento local registrado nesta loja.</div>
        )}
        {tab === 3 && devices.data?.length === 0 && (
          <div>Nenhum registro nesta página.</div>
        )}
        {tab === 2 &&
          gaps.data &&
          gaps.data.lastNumber > Number(after) &&
          gaps.data.items.length === 0 && (
            <div>Nenhuma lacuna neste intervalo.</div>
          )}
        {(after || next) && (
          <div>
            <Button
              onClick={() => {
                reset();
                page('');
              }}
            >
              Início
            </Button>
            {next && (
              <Button
                onClick={() => {
                  reset();
                  page(String(next));
                }}
              >
                Próxima página
              </Button>
            )}
          </div>
        )}
      </fieldset>
    </main>
  );
}
