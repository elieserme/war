import { useRef, useState, type FormEvent } from 'react';
import { api, ApiError } from '@/api/client';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { operationId, type Series } from '../fiscal/fiscal-next';
import { explain } from '../settings/tax-panel';

export type Tender = { id?: string | null; kind?: string };
type Profile = {
  issuer: { state: string; municipality: string; stateRegistration?: string };
  certificate?: { validFrom?: string; validUntil: string };
  series: Series[];
};
type Scope = { base: string; scope: unknown[]; refresh: (id: string) => void };
type Job = {
  status: string;
  code?: string;
  protocol?: string;
  attempts: number;
};
const labels: Record<string, string> = {
  pending: 'Aguardando envio',
  lookup: 'Consultando a chave',
  review: 'Revisão necessária',
  authorized: 'Autorizada',
  rejected: 'Rejeitada',
  cancelled: 'Cancelada',
};
function failure(error: unknown) {
  const messages: Record<string, string> = {
    unsupported_nfe_payment:
      'Confira o pagamento. Use dinheiro, Pix estático ou cartão em máquina independente.',
    unsupported_nfe_issueDate:
      'A data da venda precisa coincidir com a data local da emissão.',
    source_already_linked:
      'Já existe um documento vinculado. Atualize o histórico.',
    invalid_nfe_municipality:
      'Confira a cidade e o município no cadastro fiscal.',
    source_changed:
      'A venda foi alterada. Confira a situação antes de prosseguir.',
  };
  return error instanceof ApiError
    ? (messages[(error.problem as { code?: string }).code ?? ''] ??
        explain(error))
    : explain(error);
}
export function RequestNfce({
  base,
  scope,
  refresh,
  saleId,
  destination,
  payments = [],
}: Scope & { saleId: string; destination: string; payments?: Tender[] }) {
  const [open, setOpen] = useState(false);
  const identity = useRef({ body: '', id: '' });
  const profile = useQuery({
    queryKey: [...scope, 'issuer'],
    queryFn: () => api.get<Profile>(base),
    enabled: open,
    retry: false,
  });
  const create = useMutation({
    retry: false,
    mutationFn: (body: object) =>
      api.post<{ id: string }>(base + '/simulation/documents', body),
    onSuccess: (doc) => refresh(doc.id),
  });
  const data = profile.data;
  const series =
    data?.series.filter(
      (s) =>
        s.model === 65 && !s.terminalId && s.environment === 'homologation',
    ) ?? [];
  const details = payments
    .filter((p) => p.kind !== 'cash')
    .map((p) =>
      p.kind === 'pix'
        ? { paymentId: p.id, pixType: 'static' }
        : { paymentId: p.id, integration: 2 },
    );
  if (
    !payments.length ||
    payments.some(
      (p) =>
        p.kind !== 'cash' &&
        (!p.id || !['pix', 'credit_card', 'debit_card'].includes(p.kind ?? '')),
    )
  )
    return (
      <p>
        Confira as formas de pagamento e os identificadores da venda antes de
        emitir.
      </p>
    );
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!data || create.isPending || create.isSuccess) return;
    const fields = new FormData(e.currentTarget);
    const value = (key: string) => String(fields.get(key) ?? '').trim();
    const body = {
      saleId,
      model: '65',
      seriesId: value('series'),
      destination,
      recipient: 'consumer',
      nfe: {
        payments: details,
        issuerAddress: {
          municipality: data.issuer.municipality,
          name: value('name'),
          number: value('number'),
          district: value('district'),
          city: value('city'),
          zip: value('zip'),
        },
      },
    };
    const key = JSON.stringify(body);
    if (identity.current.body !== key)
      identity.current = { body: key, id: operationId() };
    create.mutate({ ...body, id: identity.current.id });
  }
  if (!open)
    return (
      <Button type="button" variant="outline" onClick={() => setOpen(true)}>
        Preparar NFC-e de homologação
      </Button>
    );
  if (profile.error) return <p role="alert">{failure(profile.error)}</p>;
  if (!data) return <p>Consultando estabelecimento…</p>;
  if (destination !== data.issuer.state)
    return <p>A NFC-e exige destino na UF do emitente.</p>;
  if (
    !data.issuer.stateRegistration ||
    !series.length ||
    (data.certificate?.validFrom &&
      Date.parse(data.certificate.validFrom) > Date.now()) ||
    !(Date.parse(data.certificate?.validUntil ?? '') > Date.now())
  )
    return (
      <p>
        Confira a inscrição estadual, o A1 válido e a série central 65 em
        Configurações fiscais.
      </p>
    );
  return (
    <form onSubmit={submit} className="space-y-2">
      <fieldset
        disabled={create.isPending || create.isSuccess}
        className="space-y-2"
      >
        <legend>NFC-e de homologação · endereço do emitente</legend>
        <p>
          Venda de balcão, sem frete ou despesas adicionais. Município{' '}
          {data.issuer.municipality} · {data.issuer.state}
        </p>
        <label>
          Série central
          <select
            className="block w-full rounded-md border p-2"
            name="series"
            required
            defaultValue=""
          >
            <option value="">Selecione</option>
            {series.map((s) => (
              <option key={s.id} value={s.id}>
                {s.series}
              </option>
            ))}
          </select>
        </label>
        {!!details.length && (
          <label className="block">
            <input type="checkbox" required /> Confirmo que todos os pagamentos
            eletrônicos desta venda foram por Pix estático ou cartão em máquina
            independente, sem integração.
          </label>
        )}
        {Object.entries({
          name: 'Logradouro',
          number: 'Número',
          district: 'Bairro',
          city: 'Cidade',
          zip: 'CEP (8 dígitos)',
        }).map(([name, label]) => (
          <label className="block" key={name}>
            {label}
            <Input
              required
              name={name}
              pattern={name === 'zip' ? '[0-9]{8}' : '.*\\S.*'}
            />
          </label>
        ))}
        <p>
          A solicitação recalcula os itens e reserva um número. Confira o
          documento antes de assinar.
        </p>
        <Button type="submit">Reservar número e criar NFC-e</Button>
      </fieldset>
      {create.error && <p role="alert">{failure(create.error)}</p>}
      {create.isSuccess && (
        <p role="status">
          Documento criado. Confira os itens arquivados abaixo.
        </p>
      )}
    </form>
  );
}

export function NfceStatus({
  base,
  scope,
  refresh,
  id,
  status,
  issue,
}: Scope & { id: string; status: string; issue: boolean }) {
  const url = base + '/homologation/dispatches/' + id;
  const event = useRef('');
  const job = useQuery({
    queryKey: [...scope, 'dispatch', id],
    enabled: status !== 'requested',
    retry: false,
    queryFn: async () => {
      try {
        return await api.get<Job>(url);
      } catch (e) {
        if (e instanceof ApiError && e.status === 404) return null;
        throw e;
      }
    },
    refetchInterval: (q) =>
      ['pending', 'lookup'].includes(q.state.data?.status ?? '') ? 5000 : false,
  });
  const action = useMutation({
    retry: false,
    mutationFn: async (sign: boolean) => {
      if (sign) {
        event.current ||= operationId();
        await api.post(base + '/simulation/documents/' + id + '/events', {
          id: event.current,
          action: 'sign',
        });
      } else await api.post(url);
    },
    onSuccess: (_, sign) => {
      refresh(id);
      if (!sign) void job.refetch();
    },
  });
  const j = job.data;
  return (
    <div className="space-y-2">
      <p>
        NFC-e · Homologação ·{' '}
        {status === 'requested'
          ? 'Aguardando assinatura'
          : status === 'validated'
            ? 'XML validado'
            : status}
      </p>
      {j && (
        <p role="status">
          SEFAZ · {labels[j.status] ?? j.status} {j.code} · Tentativas{' '}
          {j.attempts}
          {j.protocol && ' · Protocolo ' + j.protocol}
        </p>
      )}
      {job.error && <p role="alert">{failure(job.error)}</p>}
      {issue && status === 'requested' && (
        <Button
          type="button"
          disabled={action.isPending || action.isSuccess}
          onClick={() => action.mutate(true)}
        >
          Assinar XML com A1
        </Button>
      )}
      {issue &&
        status === 'validated' &&
        job.isSuccess &&
        j === null &&
        !job.isFetching && (
          <Button
            type="button"
            disabled={
              action.isPending ||
              (action.isSuccess && action.variables === false)
            }
            onClick={() => action.mutate(false)}
          >
            Enviar à SEFAZ em homologação
          </Button>
        )}
      {action.error && <p role="alert">{failure(action.error)}</p>}
      <Button
        type="button"
        variant="outline"
        onClick={() => {
          refresh(id);
          if (status !== 'requested') void job.refetch();
        }}
      >
        Atualizar situação
      </Button>
    </div>
  );
}
