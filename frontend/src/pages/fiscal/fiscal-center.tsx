import { useState } from 'react';
import { api, ApiError, errorMessage, rawRequest } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useStore } from '@/providers/store-provider';
import { Button } from '@/components/ui/button';
import {
  eligible,
  operationId,
  validity,
  type Series,
  type Slot,
} from './fiscal-next';
import { Receipt, receipt } from './fiscal-receipt';

type Profile = { certificate?: { validUntil: string }; series: Series[] };
type Doc = {
  id: string;
  model: string;
  status: string;
  createdAt: string;
  digest?: string;
  saleId: string;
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
type Device = {
  id: string;
  name: string;
  platform: string;
  pending: number;
  lastSeenAt?: string;
  revokedAt?: string;
};
type Command = { url: string; label: string; slot?: Slot; cancel?: boolean };
const labels: Record<string, string> = {
  pending: 'Pendente',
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
  const [selected, select] = useState('');
  const [seriesId, setSeries] = useState('');
  const [after, page] = useState('');
  const [command, setCommand] = useState<Command>();
  const [notice, notify] = useState('');
  const [preview, show] = useState<Awaited<ReturnType<typeof receipt>>>();
  const refresh = () =>
    cache.invalidateQueries({ queryKey: ['fiscal-next', scope] });
  const manage = can('fiscal.manage');
  const docsPath = base + '/simulation/documents';
  const dispatch = base + '/homologation/dispatches/' + selected;
  const profile = useRead<Profile>(scope, base);
  const docs = useRead<Doc[]>(scope, docsPath, tab === 0);
  const cursor = after ? '?after=' + encodeURIComponent(after) : '';
  const issues = useRead<{ items: Job[]; next?: string }>(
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
  const gaps = useRead<{ items: Slot[]; next?: number }>(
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
        const response = await rawRequest(docsPath + '/' + id + '/xml');
        const a = document.createElement('a');
        a.href = URL.createObjectURL(await response.blob());
        a.download = id + '.xml';
        a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 30000);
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
        <strong>
          {profile.data
            ? validity(profile.data.certificate?.validUntil)
            : 'A1 · ' +
              (profile.error ? errorMessage(profile.error) : 'Consultando…')}
        </strong>
        <Button onClick={() => void refresh()}>Atualizar</Button>
      </header>
      <nav className="flex flex-wrap gap-2">
        {tabs.map((t, i) => (
          <Button
            key={t}
            disabled={!!command || file.isPending}
            variant={tab === i ? 'default' : 'outline'}
            onClick={() => {
              reset();
              page('');
              change(i);
            }}
          >
            {t}
          </Button>
        ))}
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
      <fieldset
        disabled={!!command || file.isPending}
        className="divide-y rounded-xl border px-4 [&>div]:flex [&>div]:flex-wrap [&>div]:items-center [&>div]:justify-between [&>div]:gap-2 [&>div]:py-3"
      >
        {tab === 0 && (
          <div>
            Últimos 100 documentos · Estado local da simulação. Selecione para
            consultar o envio.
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
        {tab === 3 && (
          <div>
            Dispositivos da sua conta · O último contato não confirma conexão
            atual.
          </div>
        )}
        {active.error ? (
          <div role="alert">{errorMessage(active.error)}</div>
        ) : active.isLoading ? (
          <div>Consultando…</div>
        ) : null}
        {tab === 0 &&
          docs.data?.map((d) => (
            <div key={d.id}>
              <button
                className="text-left hover:underline"
                onClick={() => select(d.id)}
              >
                {d.model} · {status(d.status)} ·{' '}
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
                {j.accessKey} · {status(j.status)} {j.code}
                {j.cancelStatus &&
                  ' · Cancelamento ' +
                    status(j.cancelStatus) +
                    ' ' +
                    (j.cancelCode ?? '')}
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
        {[
          docs.data?.length,
          issues.data?.items.length,
          gaps.data?.items.length,
          devices.data?.length,
        ][tab] === 0 && <div>Nenhum registro nesta página.</div>}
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
function Confirmation({
  command,
  close,
}: {
  command: Command;
  close: (done: boolean) => void;
}) {
  const [id, setId] = useState(operationId);
  const [reason, setReason] = useState('');
  const { slot, cancel, url, label } = command;
  const send = useMutation({
    retry: false,
    mutationFn: () =>
      api.post(url, {
        id,
        reason: reason.trim(),
        ...(cancel ? { goodsNotDispatched: true } : {}),
        ...(slot
          ? {
              year: slot.year,
              first: slot.number,
              last: slot.number,
              reservations: [slot.documentId],
            }
          : {}),
      }),
    onSuccess: () => close(true),
  });
  return (
    <form
      className="space-y-3 rounded-xl border p-4"
      onSubmit={(e) => {
        e.preventDefault();
        if (!send.isPending && reason.trim().length >= 15) send.mutate();
      }}
    >
      <h2 className="font-bold break-all">{label}</h2>
      <fieldset disabled={send.isPending} className="space-y-3">
        {cancel && (
          <label>
            <input type="checkbox" required /> Confirmo que a mercadoria não
            saiu. O estorno da venda é separado.
          </label>
        )}
        <textarea
          className="block w-full rounded border p-2"
          required
          aria-label="Justificativa"
          placeholder="Justificativa de 15 a 255 caracteres"
          maxLength={255}
          value={reason}
          onChange={(e) => {
            setReason(e.target.value);
            if (send.isError) {
              send.reset();
              setId(operationId());
            }
          }}
        />
        {send.error && <p role="alert">{errorMessage(send.error)}</p>}
        <Button type="submit" disabled={reason.trim().length < 15}>
          Confirmar em homologação
        </Button>{' '}
        <Button variant="outline" type="button" onClick={() => close(false)}>
          Voltar
        </Button>
      </fieldset>
    </form>
  );
}
