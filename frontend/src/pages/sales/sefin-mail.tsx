import { useRef, useState, type FormEvent } from 'react';
import { api, ApiError } from '@/api/client';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { operationId } from '../fiscal/fiscal-next';

const labels = {
  pending: 'Na fila',
  retry: 'Nova tentativa agendada',
  accepted: 'Aceito pelo servidor SMTP',
  failed: 'Tentativas esgotadas',
  unknown: 'Situação indisponível',
};
type Delivery = {
  id: string;
  key: string;
  status: keyof typeof labels;
  attempts: number | null;
  createdAt: string;
  acceptedAt?: string;
  nextAttempt?: string;
};
const when = (value: string) => new Date(value).toLocaleString('pt-BR');

export function SefinMail({
  path,
  accessKey,
  allowed,
  scope,
}: {
  path: string;
  accessKey: string;
  allowed: boolean;
  scope: unknown[];
}) {
  const [open, setOpen] = useState(false);
  const pending = useRef({ id: '', recipient: '' });
  const url = path + '/mail';
  const history = useQuery({
    queryKey: [...scope, 'nfse-mail', path, accessKey],
    queryFn: () => api.get<Delivery[]>(url),
    retry: false,
    refetchInterval: (q) =>
      q.state.data?.some(
        (row) => row.status === 'pending' || row.status === 'retry',
      )
        ? 15000
        : false,
  });
  const current = history.data?.find((row) => row.key === accessKey);
  const send = useMutation({
    retry: false,
    mutationFn: (recipient: string) => {
      if (pending.current.recipient !== recipient)
        pending.current = { id: operationId(), recipient };
      return api.post(url, { ...pending.current, key: accessKey });
    },
    onSuccess: async () => {
      pending.current = { id: '', recipient: '' };
      setOpen(false);
      await history.refetch();
    },
    onError: async () => {
      await history.refetch();
    },
  });
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const fields = new FormData(e.currentTarget);
    if (!send.isPending && allowed && fields.has('confirm'))
      send.mutate(String(fields.get('recipient') ?? '').trim());
  }
  return (
    <section className="space-y-2 border-t pt-3">
      <strong>E-mail de homologação</strong>
      {history.data?.map((row) => (
        <div key={row.id} className="text-sm">
          <p>
            {when(row.createdAt)} ·{' '}
            {row.key === accessKey ? 'Nota vigente no pedido' : 'Nota anterior'}{' '}
            · {labels[row.status]}
          </p>
          <p>
            Tentativas · {row.attempts ?? '-'}{' '}
            {row.nextAttempt && ' · Próxima em ' + when(row.nextAttempt)}{' '}
            {row.acceptedAt && ' · Aceite em ' + when(row.acceptedAt)}
          </p>
        </div>
      ))}
      {current?.status === 'accepted' && (
        <p>
          O aceite pelo servidor não confirma a entrega na caixa de entrada.
        </p>
      )}
      {history.error && (
        <p role="alert">Não foi possível carregar o histórico de envio.</p>
      )}
      {allowed &&
        history.isSuccess &&
        (!current || current.status === 'failed') &&
        (!open ? (
          <Button
            type="button"
            disabled={send.isPending}
            onClick={() => {
              send.reset();
              setOpen(true);
            }}
          >
            {current ? 'Solicitar novo envio' : 'Enviar XML e PDF por e-mail'}
          </Button>
        ) : (
          <form onSubmit={submit}>
            <fieldset disabled={send.isPending} className="space-y-2">
              <label>
                Caixa de teste configurada
                <input
                  name="recipient"
                  type="email"
                  required
                  maxLength={254}
                  className="block w-full rounded-md border p-2"
                />
              </label>
              <label className="block">
                <input type="checkbox" required name="confirm" /> Confirmo o
                envio da NFS-e de teste em XML e do DANFSe em PDF para essa
                caixa.
              </label>
              <Button type="submit">Confirmar envio por e-mail</Button>
              <Button
                type="button"
                variant="outline"
                onClick={() => setOpen(false)}
              >
                Voltar
              </Button>
              {send.error && (
                <p role="alert">
                  {send.error instanceof ApiError &&
                  send.error.code === 'restricted_mailbox_required'
                    ? 'Confira a caixa de teste configurada.'
                    : 'Confira a situação da nota e o histórico antes de repetir o pedido.'}
                </p>
              )}
            </fieldset>
          </form>
        ))}
      <Button
        type="button"
        variant="outline"
        disabled={history.isFetching}
        onClick={() => void history.refetch()}
      >
        Atualizar histórico de envio
      </Button>
    </section>
  );
}
