import { useRef, useState, type FormEvent } from 'react';
import { api, ApiError } from '@/api/client';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Confirmation } from '../fiscal/fiscal-confirmation';
import { operationId, type Series } from '../fiscal/fiscal-next';
import { downloadXml, Receipt, receipt } from '../fiscal/fiscal-receipt';
import { explain } from '../settings/tax-panel';
import { InvoiceActions, type InvoiceEvent } from './sale-invoice-actions';
import {
  InvoiceFields,
  invoiceLayout,
  RetainedFields,
  retainedLayout,
  type Buyer,
  type RetainedItem,
} from './sale-invoice-fields';

export type Tender = { id?: string | null; kind?: string };
type Profile = {
  issuer: { state: string; municipality: string; stateRegistration?: string };
  certificate?: { validFrom?: string; validUntil: string };
  series: Series[];
};
type Scope = { base: string; scope: unknown[]; refresh: (id: string) => void };
type Job = {
  model: string;
  documentId: string;
  environment: string;
  events?: InvoiceEvent[];
  canRecheck?: boolean;
  authorizer: string;
  accessKey: string;
  cancelStatus?: string;
  cancelProtocol?: string;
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
    invalid_nfe_buyer_or_transport:
      'Confira CPF ou CNPJ, inscrição estadual, consumidor final e modalidade de frete.',
    retained_tax_mismatch:
      'Refaça a conferência e revise o ICMS retido de cada item.',
    invalid_retained_tax: 'Confira os valores e a alíquota do ICMS retido.',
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
type RequestProps = Scope & {
  saleId: string;
  destination: string;
  payments?: Tender[];
  buyer?: Buyer;
  recipient?: string;
  retail?: boolean;
  retained?: RetainedItem[];
};
export function RequestSaleDocument(props: RequestProps) {
  const [choice, choose] = useState<'55' | '65'>();
  const retail = props.retail ?? true;
  const invoice = !!props.buyer;
  if (!retail && !invoice)
    return (
      <p>
        Para emitir NF-e modelo 55, a venda precisa de CPF ou CNPJ do
        destinatário.
      </p>
    );
  const model = retail && invoice ? choice : retail ? '65' : '55';
  return (
    <>
      {retail && invoice && (
        <label className="block">
          Documento fiscal
          <select
            className="block w-full rounded-md border p-2"
            value={choice ?? ''}
            onChange={(e) =>
              choose(
                e.target.value === '55'
                  ? '55'
                  : e.target.value === '65'
                    ? '65'
                    : undefined,
              )
            }
          >
            <option value="">Selecione o modelo</option>
            <option value="55">NF-e · 55</option>
            <option value="65">NFC-e · 65</option>
          </select>
        </label>
      )}
      {model && <DocumentRequest key={model} {...props} model={model} />}
    </>
  );
}
function DocumentRequest({
  model,
  buyer,
  recipient = 'consumer',
  retained = [],
  base,
  scope,
  refresh,
  saleId,
  destination,
  payments = [],
}: RequestProps & { model: '55' | '65' }) {
  const title = model === '55' ? 'NF-e' : 'NFC-e';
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
        s.model === Number(model) &&
        !s.terminalId &&
        s.environment === 'homologation',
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
  const blocked =
    create.isPending ||
    create.isSuccess ||
    (create.error instanceof ApiError &&
      create.error.code === 'numbering_review_required');
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!data || blocked) return;
    const fields = new FormData(e.currentTarget);
    const value = (key: string) => String(fields.get(key) ?? '').trim();
    const body = {
      saleId,
      model,
      seriesId: value('series'),
      destination,
      recipient,
      nfe: {
        payments: details,
        ...(model === '55' ? invoiceLayout(value, recipient) : {}),
        ...(retained.length
          ? { retained: retainedLayout(value, retained) }
          : {}),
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
        Preparar {title} de homologação
      </Button>
    );
  if (profile.error) return <p role="alert">{failure(profile.error)}</p>;
  if (!data) return <p>Consultando estabelecimento…</p>;
  if (model === '65' && destination !== data.issuer.state)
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
        Confira a inscrição estadual, o A1 válido e a série central {model} em
        Configurações fiscais.
      </p>
    );
  return (
    <form onSubmit={submit} className="space-y-2">
      <fieldset disabled={blocked} className="space-y-2">
        <legend>{title} de homologação · endereço do emitente</legend>
        <p>
          Município do emitente {data.issuer.municipality} · {data.issuer.state}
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
        {model === '55' && buyer && (
          <InvoiceFields
            buyer={buyer}
            destination={destination}
            recipient={recipient}
            origin={data.issuer.state}
          />
        )}
        <RetainedFields items={retained} />
        <p>
          A solicitação recalcula os itens e reserva um número. Confira o
          documento antes de assinar.
        </p>
        <Button type="submit">Reservar número e criar {title}</Button>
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

export function SaleDocumentStatus({
  base,
  scope,
  refresh,
  id,
  status,
  issue,
  saleId,
  cancel = false,
  model = '65',
  manage = false,
}: Scope & {
  id: string;
  status: string;
  issue: boolean;
  saleId?: string;
  cancel?: boolean;
  model?: '55' | '65';
  manage?: boolean;
}) {
  const url = base + '/homologation/dispatches/' + id;
  const [confirm, setConfirm] = useState(false);
  const [submitted, setSubmitted] = useState(false);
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
      ['pending', 'lookup'].includes(q.state.data?.events?.[0]?.status ?? '') ||
      ['pending', 'lookup'].includes(
        q.state.data?.cancelStatus ?? q.state.data?.status ?? '',
      )
        ? 5000
        : false,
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
  const available =
    job.isSuccess &&
    model === '65' &&
    j?.authorizer === 'SP65' &&
    j.status === 'authorized' &&
    !!j.protocol &&
    !j.cancelStatus &&
    !submitted;
  const xml = useMutation({
    retry: false,
    mutationFn: () => downloadXml(base + '/simulation/documents', id),
  });
  const print = useMutation({
    retry: false,
    mutationFn: async () => {
      const r = await api.get<{
        id: string;
        saleId: string;
        signedXml: string;
        protocol: string;
      }>(url + '/receipt');
      if (
        !saleId ||
        r.id !== id ||
        r.saleId !== saleId ||
        !j ||
        r.protocol !== j.protocol
      )
        throw new Error('Documento incompatível');
      return receipt(r.signedXml, r.protocol, j.accessKey);
    },
  });
  return (
    <div className="space-y-2">
      <p>
        {model === '55' ? 'NF-e · 55' : 'NFC-e'} · Homologação ·{' '}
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
      {model === '55' &&
        j?.model === '55' &&
        j.documentId === id &&
        j.environment === 'homologation' &&
        job.isSuccess && (
          <InvoiceActions
            job={j}
            url={url}
            manage={manage}
            cancel={cancel}
            refresh={async () => {
              refresh(id);
              await job.refetch();
            }}
          />
        )}
      {j?.cancelStatus ? (
        <p role="status">
          Cancelamento · {labels[j.cancelStatus] ?? j.cancelStatus}
          {j.cancelProtocol && ' · Protocolo ' + j.cancelProtocol}
        </p>
      ) : (
        submitted && (
          <p role="status">
            Cancelamento solicitado. Atualize a situação para conferir o
            resultado.
          </p>
        )
      )}
      {status !== 'requested' && (
        <Button
          type="button"
          variant="outline"
          disabled={xml.isPending}
          onClick={() => xml.mutate()}
        >
          Baixar XML assinado
        </Button>
      )}
      {xml.error && <p role="alert">{failure(xml.error)}</p>}
      {available && saleId && (
        <>
          <Button
            type="button"
            variant="outline"
            disabled={print.isPending || confirm}
            onClick={() => print.mutate()}
          >
            Visualizar DANFE
          </Button>
          {print.data && (
            <Receipt data={print.data} close={() => print.reset()} />
          )}
          {print.error && (
            <p role="alert">
              Não foi possível validar o DANFE desta venda. Atualize a situação
              do documento.
            </p>
          )}
          {cancel && !confirm && (
            <Button
              type="button"
              variant="outline"
              disabled={print.isPending}
              onClick={() => setConfirm(true)}
            >
              Cancelar NFC-e
            </Button>
          )}
          {cancel && confirm && (
            <Confirmation
              command={{
                url: url + '/cancellation',
                cancel: true,
                label: 'Cancelar NFC-e de homologação · ' + j.accessKey,
              }}
              close={(done) => {
                setConfirm(false);
                if (done) {
                  setSubmitted(true);
                  void job.refetch();
                  refresh(id);
                }
              }}
            />
          )}
        </>
      )}
      {job.error && <p role="alert">{failure(job.error)}</p>}
      {issue && status === 'requested' && (
        <Button
          type="button"
          disabled={
            action.isPending ||
            action.isSuccess ||
            (action.error instanceof ApiError &&
              action.error.code === 'reservation_review_required')
          }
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
