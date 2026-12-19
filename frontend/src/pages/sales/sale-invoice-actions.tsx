import { useRef, useState, type FormEvent } from 'react';
import { api, ApiError, rawRequest } from '@/api/client';
import { useMutation } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { operationId } from '../fiscal/fiscal-next';
import { explain } from '../settings/tax-panel';
import { Danfe, readInvoice } from './sale-danfe';

export type InvoiceEvent = {
  revision: number;
  action: 'nfe_cancel' | 'nfe_correct';
  status: string;
  protocol?: string;
  reason?: string;
  createdAt: string;
};
type Job = {
  status: string;
  authorizer: string;
  protocol?: string;
  accessKey: string;
  canRecheck?: boolean;
  events?: InvoiceEvent[];
};
const actions = {
  cancel: 'Cancelar NF-e',
  correct: 'Emitir CC-e',
  recheck: 'Consultar pela chave',
};
const states: Record<string, string> = {
  lookup: 'Consultando a chave',
  pending: 'Aguardando envio',
  accepted: 'Aceito',
  rejected: 'Rejeitado',
  review: 'Revisão necessária',
};
const errors: Record<string, string> = {
  event_unresolved: 'Aguarde a conclusão do evento anterior.',
  cancellation_window_unavailable: 'Prazo de cancelamento indisponível.',
  source_changed: 'Verifique se houve devolução ou alteração da venda.',
  correction_limit: 'Limite de cartas atingido.',
  recheck_unavailable: 'Consulta adicional indisponível. Atualize a situação.',
};
export function InvoiceActions({
  job,
  url,
  manage,
  cancel,
  refresh,
}: {
  job: Job;
  url: string;
  manage: boolean;
  cancel: boolean;
  refresh: () => Promise<unknown>;
}) {
  const [mode, setMode] = useState<keyof typeof actions>();
  const [preview, setPreview] = useState<ReturnType<typeof readInvoice>>();
  const identity = useRef({ key: '', id: '' });
  const events = job.events ?? [];
  const last = events[0];
  const blocked = last && ['pending', 'lookup', 'review'].includes(last.status);
  const authorized = job.status === 'authorized' && !!job.protocol;
  const editable = manage && authorized && job.authorizer === 'SP' && !blocked;
  const allowed =
    mode === 'recheck'
      ? manage && job.canRecheck
      : editable && (mode !== 'cancel' || cancel);
  const file = useMutation({
    retry: false,
    mutationFn: async (print: boolean) => {
      const response = await rawRequest(url + '/processed');
      const xml = await response.text();
      const data = readInvoice(xml, job.accessKey, job.protocol!);
      if (print) {
        setPreview(data);
        return;
      }
      const a = document.createElement('a');
      a.href = URL.createObjectURL(
        new Blob([xml], { type: 'application/xml' }),
      );
      a.download = job.accessKey + '-procNFe.xml';
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 30000);
    },
  });
  const send = useMutation({
    retry: false,
    mutationFn: ({ path, body }: { path: string; body: object }) =>
      api.post(url + path, body),
    onSuccess: async () => {
      setMode(undefined);
      identity.current = { key: '', id: '' };
      await refresh();
    },
  });
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!mode || !allowed || send.isPending) return;
    const fields = new FormData(e.currentTarget);
    const reason = String(fields.get('reason') ?? '').trim();
    if (reason.length < 15 || !fields.has('confirmed')) return;
    const key = JSON.stringify([mode, reason]);
    if (identity.current.key !== key)
      identity.current = { key, id: operationId() };
    const common = { id: identity.current.id, reason };
    send.mutate(
      mode === 'recheck'
        ? { path: '/recheck', body: common }
        : {
            path: '/invoice-events',
            body: {
              ...common,
              action: mode,
              goodsNotDispatched: mode === 'cancel',
            },
          },
    );
  }
  return (
    <div className="space-y-2">
      {(authorized || job.status === 'cancelled') && (
        <Button
          type="button"
          variant="outline"
          disabled={file.isPending}
          onClick={() => file.mutate(false)}
        >
          XML com protocolo
        </Button>
      )}
      {authorized && !(last?.action === 'nfe_cancel' && blocked) && (
        <>
          <Button
            type="button"
            variant="outline"
            disabled={file.isPending || !!mode}
            onClick={() => file.mutate(true)}
          >
            Visualizar DANFE A4
          </Button>
          {preview && (
            <Danfe data={preview} close={() => setPreview(undefined)} />
          )}
        </>
      )}
      {file.error && (
        <p role="alert">
          Falha ao obter ou validar o XML autorizado. Confira a chave e o
          protocolo.
        </p>
      )}
      {last && (
        <p role="status">
          {last.action === 'nfe_cancel' ? 'Cancelamento' : 'CC-e'} ·{' '}
          {states[last.status] ?? last.status} {last.protocol}
        </p>
      )}
      {events.length > 0 && (
        <details>
          <summary>Histórico de eventos</summary>
          {events
            .filter((e) => e.status !== 'lookup')
            .map((e) => (
              <p key={e.revision}>
                {new Date(e.createdAt).toLocaleString('pt-BR')} ·{' '}
                {e.action === 'nfe_cancel' ? 'Cancelamento' : 'CC-e'} ·{' '}
                {states[e.status] ?? e.status} {e.protocol} {e.reason}
              </p>
            ))}
        </details>
      )}
      {!mode && !send.isPending && (
        <>
          {manage && job.canRecheck && (
            <Button type="button" onClick={() => setMode('recheck')}>
              {actions.recheck}
            </Button>
          )}
          {editable && (
            <Button
              type="button"
              variant="outline"
              onClick={() => setMode('correct')}
            >
              {actions.correct}
            </Button>
          )}
          {editable && cancel && (
            <Button
              type="button"
              variant="outline"
              onClick={() => setMode('cancel')}
            >
              {actions.cancel}
            </Button>
          )}
        </>
      )}
      {mode && allowed && (
        <form onSubmit={submit} className="space-y-2 rounded-md border p-3">
          <fieldset disabled={send.isPending} className="space-y-2">
            <legend className="font-semibold">
              {actions[mode]} · Homologação
            </legend>
            <p className="break-all">{job.accessKey}</p>
            <label className="block">
              {mode === 'correct'
                ? 'Correção consolidada, incluindo as anteriores'
                : 'Justificativa'}{' '}
              (mínimo de 15 caracteres)
              <textarea
                name="reason"
                className="block w-full rounded-md border p-2"
                required
                minLength={15}
                maxLength={mode === 'correct' ? 1000 : 255}
                onChange={(e) => {
                  e.target.value = e.target.value.replace(/[\r\n\t]/g, ' ');
                  e.target.setCustomValidity(
                    e.target.value.trim().length < 15
                      ? 'Informe ao menos 15 caracteres.'
                      : '',
                  );
                }}
              />
            </label>
            <label className="block">
              <input required type="checkbox" name="confirmed" />{' '}
              {mode === 'cancel'
                ? 'Confirmo que a mercadoria não saiu. O estorno comercial é separado.'
                : mode === 'correct'
                  ? 'Revisei a correção e confirmei que não altera valores, tributos, identidade das partes ou datas de emissão e saída.'
                  : 'Solicito apenas a consulta da chave, sem reenviar a NF-e.'}
            </label>
            {send.error && (
              <p role="alert">
                {(send.error instanceof ApiError &&
                  errors[send.error.code ?? '']) ||
                  explain(send.error)}
              </p>
            )}
            <Button type="submit">Confirmar em homologação</Button>
            <Button
              type="button"
              variant="outline"
              onClick={() => {
                setMode(undefined);
                send.reset();
              }}
            >
              Voltar
            </Button>
          </fieldset>
        </form>
      )}
    </div>
  );
}
