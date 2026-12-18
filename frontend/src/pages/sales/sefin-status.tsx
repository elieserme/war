import { useRef, useState, type FormEvent } from 'react';
import { api, rawRequest } from '@/api/client';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { operationId } from '../fiscal/fiscal-next';
import { downloadXml } from '../fiscal/fiscal-receipt';
import { explain } from '../settings/tax-panel';
import { SefinMail } from './sefin-mail';
import { Replacement } from './sefin-replacement';

type Reply = {
  mailEnabled?: boolean;
  hasMail?: boolean;
  originalKey?: string;
  canReplace?: boolean;
  id: string;
  environment: string;
  enabled: boolean;
  status: string;
  attempts: number;
  key?: string;
  number?: string;
  canRecheck?: boolean;
  canCancel?: boolean;
  problem?: string;
};
const messages: Record<string, string> = {
  nfse_cancel_pending: 'Cancelamento na fila. A venda permanece bloqueada.',
  nfse_cancel_lookup:
    'Aguardando confirmação do cancelamento. A venda permanece bloqueada.',
  nfse_cancel_review: 'Revise o cancelamento. A venda permanece bloqueada.',
  nfse_cancelled:
    'NFS-e cancelada em produção restrita. O estorno da venda é separado.',
  nfse_replace_pending: 'Substituição na fila',
  nfse_replace_lookup: 'Consultando a DPS substituta',
  nfse_replace_review: 'Substituição em revisão',
  nfse_link_pending: 'Aguardando evento de substituição',
  nfse_link_lookup: 'Consultando vínculo entre as notas',
  nfse_link_review: 'Vínculo entre as notas em revisão',
  nfse_pending: 'Na fila para envio à Sefin.',
  nfse_lookup:
    'Aguardando confirmação. A consulta pela DPS não repete o envio.',
  nfse_review: 'É preciso revisar a situação da DPS.',
  nfse_authorized: 'NFS-e autorizada em produção restrita. Sem valor fiscal.',
};
const errors: Record<string, string> = {
  certificate_required: 'Verifique o certificado A1.',
  access_denied:
    'A Sefin não permitiu o acesso. Confira as credenciais de teste.',
  invalid_response: 'Não foi possível validar o retorno da Sefin.',
  archive_mismatch: 'O arquivo não confere com o registro original.',
  issuer_state_mismatch: 'Confira a UF configurada no Worker.',
  request_not_accepted:
    'Confira o leiaute e os dados enviados antes de solicitar uma consulta.',
  lookup_limit: 'Limite de consultas atingido.',
};
export function SefinStatus({
  base,
  id,
  issue,
  manage,
  showHistory = false,
  status,
  refresh,
  scope,
}: {
  base: string;
  id: string;
  issue: boolean;
  manage: boolean;
  showHistory?: boolean;
  status: string;
  refresh: (id: string) => void;
  scope: unknown[];
}) {
  const path = base + '/homologation/nfse/' + id;
  const [confirm, setConfirm] = useState('');
  const [replace, setReplace] = useState(false);
  const changeLookup = useRef({ id: '', reason: '' });
  const linkLookup = useRef({ id: '', reason: '' });
  const cancellation = useRef({ id: '', code: 0, reason: '' });
  const issueLookup = useRef({ id: '', reason: '' });
  const eventLookup = useRef({ id: '', reason: '' });
  const job = useQuery({
    queryKey: [...scope, 'sefin', id],

    retry: false,
    queryFn: async () => {
      const data = await api.get<Reply>(path);
      if (data.id !== id || data.environment !== 'restricted')
        throw new Error('Resposta incompatível');
      return data;
    },
    refetchInterval: (q) =>
      [
        'nfse_replace_pending',
        'nfse_replace_lookup',
        'nfse_link_pending',
        'nfse_link_lookup',
        'nfse_lookup',
        'nfse_pending',
        'nfse_cancel_lookup',
        'nfse_cancel_pending',
      ].includes(q.state.data?.status ?? '')
        ? 10000
        : false,
  });
  const send = useMutation({
    retry: false,
    mutationFn: (reason?: string | { code: number; reason: string }) => {
      if (typeof reason === 'object') {
        if (
          cancellation.current.code !== reason.code ||
          cancellation.current.reason !== reason.reason
        )
          cancellation.current = { id: operationId(), ...reason };
        return api.post(path + '/cancellation', {
          ...cancellation.current,
          key: data?.key,
        });
      }
      if (!reason) return api.post(path);
      const identity = linking
        ? linkLookup
        : replacing
          ? changeLookup
          : cancelling
            ? eventLookup
            : issueLookup;
      if (identity.current.reason !== reason)
        identity.current = { id: operationId(), reason };
      return api.post(path + '/recheck', identity.current);
    },
    onSuccess: async () => {
      setConfirm('');
      refresh(id);
      await job.refetch();
    },
  });
  const pdf = useMutation({
    retry: false,
    mutationFn: async ({
      key,
      original,
    }: {
      key: string;
      original: boolean;
    }) => {
      const url = path + (original ? '/original' : '') + '/danfse.pdf';
      const response = await rawRequest(url, { query: { key } });
      if (
        response.headers.get('content-type')?.split(';')[0] !==
        'application/pdf'
      )
        throw new Error('Formato de DANFSe inválido');
      const link = document.createElement('a');
      link.href = URL.createObjectURL(await response.blob());
      link.download = 'DANFSe-' + key + '.pdf';
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 30000);
    },
  });
  const file = useMutation({
    retry: false,
    mutationFn: (
      event: boolean | 'original' | 'original-dps' | 'replacement',
    ) =>
      typeof event === 'string'
        ? downloadXml(path, event)
        : event
          ? downloadXml(path, 'cancellation')
          : downloadXml(base + '/homologation/nfse', id),
  });
  const data = job.data;
  const current = data?.status ?? status;
  const cancelling = current.startsWith('nfse_cancel');
  const actionId = current + '-' + (data?.key ?? '');
  const replacing = current.startsWith('nfse_replace_');
  const linking = current.startsWith('nfse_link_');
  const cancel = manage && data?.canCancel && current === 'nfse_authorized';
  const recheck =
    manage &&
    data?.canRecheck &&
    [
      'nfse_review',
      'nfse_cancel_review',
      'nfse_replace_review',
      'nfse_link_review',
    ].includes(current);
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const fields = new FormData(e.currentTarget);
    if (!data?.enabled || job.error) return;
    if (!fields.has('confirm') || send.isPending) return;
    if (cancel) {
      const code = Number(fields.get('code'));
      const reason = String(fields.get('reason') ?? '').trim();
      if (
        [1, 2, 9].includes(code) &&
        reason.length >= 15 &&
        reason.length <= 255
      )
        send.mutate({ code, reason });
    } else if (recheck) {
      const reason = String(fields.get('reason') ?? '').trim();
      if (reason.length >= 10) send.mutate(reason);
    } else if (issue && current === 'dps_signed') send.mutate(undefined);
  }
  return (
    <section className="space-y-2 rounded-md border p-3">
      <strong>Sefin Nacional · Produção restrita</strong>
      {current === 'dps_signed' ? (
        <p>
          DPS assinada com A1. Sem transmissão ou autorização da NFS-e
          registrada.
        </p>
      ) : (
        <p role="status">
          {messages[current]} {data && 'Tentativas · ' + data.attempts}
        </p>
      )}
      {data?.problem && (
        <p>
          {errors[data.problem] ??
            'Confira a situação com o responsável fiscal.'}
        </p>
      )}
      {(current === 'nfse_authorized' || cancelling || replacing || linking) &&
        data?.key && (
          <>
            <p className="break-all">
              NFS-e {data.number} · Chave {data.key}
            </p>
            <Button
              type="button"
              disabled={pdf.isPending || !!job.error}
              onClick={() => pdf.mutate({ key: data.key!, original: false })}
            >
              Baixar DANFSe em PDF
            </Button>
            <Button
              type="button"
              disabled={file.isPending}
              onClick={() => file.mutate(false)}
            >
              Baixar XML da NFS-e
            </Button>
            {current === 'nfse_cancelled' && (
              <Button
                type="button"
                disabled={file.isPending}
                onClick={() => file.mutate(true)}
              >
                Baixar XML do cancelamento
              </Button>
            )}
          </>
        )}
      {(replacing || linking) && (
        <p>
          Aguardando a conferência das duas chaves. A substituição mantém o
          bloqueio de estorno da venda.
        </p>
      )}
      {(manage || showHistory) &&
        data?.key &&
        !job.error &&
        (data.hasMail ||
          (manage && data.mailEnabled && current === 'nfse_authorized')) && (
          <SefinMail
            key={id + data.key}
            path={path}
            accessKey={data.key}
            allowed={
              manage && !!data.mailEnabled && current === 'nfse_authorized'
            }
            scope={scope}
          />
        )}
      {data?.originalKey && (
        <div className="space-y-2">
          <p className="break-all">Nota substituída · {data.originalKey}</p>
          <Button
            type="button"
            disabled={pdf.isPending || !!job.error}
            onClick={() =>
              pdf.mutate({ key: data.originalKey!, original: true })
            }
          >
            Baixar DANFSe original em PDF
          </Button>
          <Button
            type="button"
            disabled={file.isPending}
            onClick={() => file.mutate('original')}
          >
            Baixar NFS-e original
          </Button>
          <Button
            type="button"
            disabled={file.isPending}
            onClick={() => file.mutate('original-dps')}
          >
            Baixar DPS original
          </Button>
          <Button
            type="button"
            disabled={file.isPending}
            onClick={() => file.mutate('replacement')}
          >
            Baixar evento de substituição
          </Button>
        </div>
      )}
      {data?.enabled &&
        data.canReplace &&
        data.key &&
        issue &&
        manage &&
        current === 'nfse_authorized' &&
        !job.error &&
        confirm !== actionId &&
        (replace ? (
          <Replacement
            key={data.key}
            originalKey={data.key}
            path={path}
            close={() => setReplace(false)}
            refresh={async () => {
              setReplace(false);
              refresh(id);
              await job.refetch();
            }}
          />
        ) : (
          <Button type="button" onClick={() => setReplace(true)}>
            Substituir NFS-e
          </Button>
        ))}
      {data?.enabled === false && current === 'dps_signed' && (
        <p>O envio à Sefin está desativado neste ambiente.</p>
      )}
      {data?.enabled &&
        (!replace || !cancel || !!job.error) &&
        ((issue && current === 'dps_signed') || recheck || cancel) &&
        (confirm !== actionId ? (
          <Button
            type="button"
            disabled={send.isPending || !!job.error}
            onClick={() => setConfirm(actionId)}
          >
            {cancel
              ? 'Cancelar NFS-e'
              : recheck
                ? linking
                  ? 'Consultar evento de substituição'
                  : replacing
                    ? 'Consultar DPS substituta'
                    : cancelling
                      ? 'Consultar cancelamento'
                      : 'Consultar pela DPS'
                : 'Preparar envio à Sefin'}
          </Button>
        ) : (
          <form key={actionId} onSubmit={submit}>
            <fieldset disabled={send.isPending} className="space-y-2">
              {cancel && (
                <label>
                  Motivo do cancelamento
                  <select
                    name="code"
                    required
                    defaultValue=""
                    className="block w-full rounded-md border p-2"
                  >
                    <option value="">Selecione o motivo</option>
                    <option value="1">Erro na emissão</option>
                    <option value="2">Serviço não prestado</option>
                    <option value="9">Outros</option>
                  </select>
                </label>
              )}
              {recheck || cancel ? (
                <label>
                  Justificativa
                  <input
                    required
                    name="reason"
                    className="block w-full rounded-md border p-2"
                    minLength={cancel ? 15 : 10}
                    maxLength={cancel ? 255 : 500}

                    onChange={(e) =>
                      e.target.setCustomValidity(
                        e.target.value.trim().length < (cancel ? 15 : 10)
                          ? cancel
                            ? 'Informe pelo menos 15 caracteres.'
                            : 'Informe pelo menos 10 caracteres.'
                          : '',
                      )
                    }
                  />
                </label>
              ) : (
                <p>
                  O Worker enviará a DPS assinada ao ambiente de testes. O
                  estorno e a devolução da venda ficarão bloqueados após a
                  solicitação.
                </p>
              )}
              <label className="block">
                <input type="checkbox" name="confirm" required />{' '}
                {cancel
                  ? 'Confirmo o cancelamento da NFS-e de teste. A venda não será estornada automaticamente.'
                  : recheck
                    ? 'Solicito apenas a consulta, sem retransmissão.'
                    : 'Conferi a DPS e confirmo o uso de dados de teste.'}
              </label>
              <Button type="submit">
                {cancel
                  ? 'Assinar e solicitar cancelamento'
                  : recheck
                    ? 'Confirmar consulta'
                    : 'Enviar em produção restrita'}
              </Button>
              <Button
                type="button"
                variant="outline"
                onClick={() => setConfirm('')}
              >
                Voltar
              </Button>
            </fieldset>
          </form>
        ))}
      <Button
        type="button"
        variant="outline"
        disabled={job.isFetching}
        onClick={() => {
          refresh(id);
          void job.refetch();
        }}
      >
        Atualizar situação
      </Button>
      {pdf.error && (
        <p role="alert">
          Não foi possível baixar o DANFSe. Atualize a situação e confira a
          chave da nota.
        </p>
      )}
      {(job.error || send.error || file.error) && (
        <p role="alert">{explain(job.error || send.error || file.error)}</p>
      )}
    </section>
  );
}
