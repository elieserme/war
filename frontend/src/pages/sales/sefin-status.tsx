import { useRef, useState, type FormEvent } from 'react';
import { api } from '@/api/client';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { operationId } from '../fiscal/fiscal-next';
import { downloadXml } from '../fiscal/fiscal-receipt';
import { explain } from '../settings/tax-panel';

type Reply = {
  id: string;
  environment: string;
  enabled: boolean;
  status: string;
  attempts: number;
  key?: string;
  number?: string;
  canRecheck?: boolean;
  problem?: string;
};
const messages: Record<string, string> = {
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
  status,
  refresh,
  scope,
}: {
  base: string;
  id: string;
  issue: boolean;
  manage: boolean;
  status: string;
  refresh: (id: string) => void;
  scope: unknown[];
}) {
  const path = base + '/homologation/nfse/' + id;
  const [confirm, setConfirm] = useState(false);
  const identity = useRef({ id: '', reason: '' });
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
      ['nfse_lookup', 'nfse_pending'].includes(q.state.data?.status ?? '')
        ? 10000
        : false,
  });
  const send = useMutation({
    retry: false,
    mutationFn: (reason?: string) => {
      if (!reason) return api.post(path);
      if (identity.current.reason !== reason)
        identity.current = { id: operationId(), reason };
      return api.post(path + '/recheck', identity.current);
    },
    onSuccess: async () => {
      setConfirm(false);
      refresh(id);
      await job.refetch();
    },
  });
  const file = useMutation({
    retry: false,
    mutationFn: () => downloadXml(base + '/homologation/nfse', id),
  });
  const data = job.data;
  const current = data?.status ?? status;
  const recheck = manage && data?.canRecheck && current === 'nfse_review';
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const fields = new FormData(e.currentTarget);
    if (!data?.enabled || job.error) return;
    if (!fields.has('confirm') || send.isPending) return;
    if (recheck) {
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
      {current === 'nfse_authorized' && data?.key && (
        <>
          <p className="break-all">
            NFS-e {data.number} · Chave {data.key}
          </p>
          <Button
            type="button"
            disabled={file.isPending}
            onClick={() => file.mutate()}
          >
            Baixar XML da NFS-e
          </Button>
        </>
      )}
      {data?.enabled === false && current === 'dps_signed' && (
        <p>O envio à Sefin está desativado neste ambiente.</p>
      )}
      {data?.enabled &&
        ((issue && current === 'dps_signed') || recheck) &&
        (!confirm ? (
          <Button
            type="button"
            disabled={send.isPending || !!job.error}
            onClick={() => setConfirm(true)}
          >
            {recheck ? 'Consultar pela DPS' : 'Preparar envio à Sefin'}
          </Button>
        ) : (
          <form onSubmit={submit}>
            <fieldset disabled={send.isPending} className="space-y-2">
              {recheck ? (
                <label>
                  Justificativa
                  <input
                    required
                    name="reason"
                    className="block w-full rounded-md border p-2"
                    minLength={10}
                    maxLength={500}

                    onChange={(e) =>
                      e.target.setCustomValidity(
                        e.target.value.trim().length < 10
                          ? 'Informe pelo menos 10 caracteres.'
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
                {recheck
                  ? 'Solicito apenas a consulta, sem retransmissão.'
                  : 'Conferi a DPS e confirmo o uso de dados de teste.'}
              </label>
              <Button type="submit">
                {recheck ? 'Confirmar consulta' : 'Enviar em produção restrita'}
              </Button>
              <Button
                type="button"
                variant="outline"
                onClick={() => setConfirm(false)}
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
      {(job.error || send.error || file.error) && (
        <p role="alert">{explain(job.error || send.error || file.error)}</p>
      )}
    </section>
  );
}
