import { useState, type FormEvent } from 'react';
import { api } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import {
  explain,
  problems,
  recipients,
  Result,
  type Snapshot,
} from '../settings/tax-panel';
import { ArchiveService, Declaration } from './sale-dps';
import { ArchivedBuyer, type InvoiceArchive } from './sale-invoice-fields';
import {
  RequestSaleDocument,
  SaleDocumentStatus,
  type Tender,
} from './sale-nfce';

type Lines = {
  saleId: string;
  issueDate: string;
  excluded?: number;
  items: {
    id: string;
    product: { name: string; sku: string };
    tax?: Snapshot;
    problem?: { code: string };
  }[];
};
type Doc = { id: string; status: string; model: string; createdAt: string };
const states =
  'AC AL AP AM BA CE DF ES GO MA MT MS MG PA PB PR PE PI RJ RN RS RO RR SC SP SE TO'.split(
    ' ',
  );

function Items({ data, saved }: { data: Lines; saved: boolean }) {
  const pending = data.items.filter((i) => !i.tax).length;
  return (
    <div className="space-y-2">
      <p role="status">
        Competência {data.issueDate} · {data.items.length} item(ns) · {pending}{' '}
        pendência(s)
      </p>
      {!!data.excluded && (
        <p>
          {data.excluded} item(ns) de outra categoria. Faça a conferência
          separadamente.
        </p>
      )}
      {data.items.map((line) => (
        <details key={line.id} className="rounded-md border p-2">
          <summary className="cursor-pointer break-words">
            {line.product.sku} · {line.product.name} ·{' '}
            {line.tax ? 'Calculado' : 'Pendente'}
          </summary>
          {line.tax && (
            <Result
              saved={saved}
              data={{
                ...line.tax,
                item: { ...line.tax.item, name: line.product.name },
                variant: { sku: line.product.sku },
              }}
            />
          )}
          {!line.tax && (
            <p className="text-destructive">
              {problems[line.problem?.code ?? ''] ??
                'Confira o cadastro fiscal do item.'}
            </p>
          )}
        </details>
      ))}
    </div>
  );
}
export function SaleTaxes({
  saleId,
  serviceOrderId,
  storeId,
  completed,
  counter = false,
  customerDocument,
  customerName,
  freight = false,
  other = false,
  payments,
}: {
  saleId: string;
  storeId: string;
  serviceOrderId?: string;
  completed: boolean;
  counter?: boolean;
  customerDocument?: string | null;
  customerName?: string | null;
  freight?: boolean;
  other?: boolean;
  payments?: Tender[];
}) {
  const { company, user, can } = useAuth();
  const client = useQueryClient();
  const issue = completed && can('fiscal.issue');
  const [service, change] = useState(!!serviceOrderId);
  const [docId, select] = useState('');
  const [open, toggle] = useState(false);
  const base = '/fiscal/establishments/' + storeId;
  const path = base + '/tax/sales/' + saleId;
  const key = ['sale-taxes', company?.id, user?.id, storeId, saleId];
  function refresh(id: string) {
    select(id);
    void client.invalidateQueries({ queryKey: key, exact: true });
    void client.invalidateQueries({ queryKey: [...key, id], exact: true });
  }
  const history = useQuery({
    queryKey: key,
    enabled: open,
    queryFn: () => api.get<Doc[]>(path),
    retry: false,
  });
  const detail = useQuery({
    queryKey: [...key, docId],
    enabled: open && !!docId,
    retry: false,
    queryFn: async () => {
      const { snapshot, document, events } = await api.get<{
        events?: { action: string; reason?: string }[];
        snapshot: Lines &
          InvoiceArchive & {
            issuer?: { regime: string };
            series?: number;
            number?: number;
          };
        document?: Doc;
      }>(base + '/simulation/documents/' + docId);
      if (snapshot.saleId !== saleId)
        throw new Error('Este documento pertence a outra venda.');
      return {
        snapshot,
        document,
        numberId: events?.find((e) => e.action === 'sign_dps')?.reason,
      };
    },
  });
  const preview = useMutation({
    mutationFn: (input: Record<string, string | null>) =>
      api.post<Lines>(path + '/preview', input),
    retry: false,
  });
  function run(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    preview.mutate({
      operation: service ? 'service' : 'sale',
      destination: String(form.get('destination')),
      recipient: String(form.get('recipient')),
      municipality: service ? String(form.get('municipality')) : null,
    });
  }
  return (
    <section className="min-w-0 space-y-3 rounded-xl border p-4 text-sm">
      <Button
        type="button"
        variant="outline"
        aria-expanded={open}
        onClick={() => {
          if (open) {
            preview.reset();
            change(!!serviceOrderId);
            select('');
          }
          toggle(!open);
        }}
      >
        Conferência tributária
      </Button>
      {open && (
        <>
          {completed ? (
            <form
              className="space-y-3"
              onChange={() => preview.reset()}
              onSubmit={run}
            >
              <p>
                Prévia por categoria, com as regras aplicáveis na data da venda.
                Não reserva número nem autoriza emissão.
              </p>
              <fieldset
                disabled={preview.isPending}
                className="space-y-2 [&_select]:block [&_select]:w-full [&_select]:rounded-md [&_select]:border [&_select]:p-2"
              >
                <label className="block">
                  Categoria
                  <select
                    value={service ? 'service' : 'sale'}
                    onChange={(e) => change(e.target.value === 'service')}
                  >
                    <option value="sale">Mercadorias</option>
                    <option value="service">Serviços</option>
                  </select>
                </label>
                <label className="block">
                  UF de destino
                  <select name="destination" required defaultValue="">
                    <option value="">Selecione</option>
                    {states.map((s) => (
                      <option key={s}>{s}</option>
                    ))}
                  </select>
                </label>
                <label className="block">
                  Destinatário
                  <select
                    key={String(service)}
                    name="recipient"
                    required
                    defaultValue=""
                  >
                    <option value="">Selecione</option>
                    {Object.entries(recipients)
                      .filter(([v]) => !service || v !== 'exempt')
                      .map(([v, label]) => (
                        <option key={v} value={v}>
                          {label}
                        </option>
                      ))}
                  </select>
                </label>
                {service && (
                  <label className="block">
                    Município · código IBGE
                    <Input name="municipality" required pattern="[0-9]{7}" />
                  </label>
                )}
                <Button type="submit">
                  {preview.isPending ? 'Calculando…' : 'Conferir itens'}
                </Button>
              </fieldset>
              {preview.error && <p role="alert">{explain(preview.error)}</p>}
              {preview.data && <Items data={preview.data} saved={false} />}
            </form>
          ) : (
            <p>A prévia exige uma venda concluída.</p>
          )}
          {issue &&
            preview.data?.saleId === saleId &&
            preview.variables?.operation === 'service' &&
            preview.data.items.length > 0 &&
            preview.data.items.every((i) => i.tax && !i.problem) &&
            history.isSuccess &&
            !history.data.some(
              (d) =>
                d.model === 'nfse' &&
                !['cancelled', 'rejected', 'abandoned'].includes(d.status),
            ) && (
              <ArchiveService
                base={base}
                refresh={refresh}
                saleId={saleId}
                serviceOrderId={serviceOrderId}
                context={preview.variables}
                codes={preview.data.items.map((i) => i.tax?.item.serviceCode)}
              />
            )}
          {counter &&
            issue &&
            preview.data &&
            preview.data.saleId === saleId &&
            preview.variables?.operation === 'sale' &&
            !preview.data.excluded &&
            preview.data.items.length > 0 &&
            preview.data.items.every((i) => i.tax && !i.problem) &&
            history.isSuccess &&
            !history.data.some(
              (d) =>
                d.model !== 'nfse' &&
                !['cancelled', 'rejected', 'abandoned'].includes(d.status),
            ) && (
              <RequestSaleDocument
                recipient={preview.variables.recipient!}
                buyer={
                  customerDocument
                    ? {
                        document: customerDocument,
                        name: customerName,
                        freight,
                      }
                    : undefined
                }
                retail={
                  !freight &&
                  !other &&
                  preview.variables.recipient === 'consumer' &&
                  (!customerDocument ||
                    customerDocument.replace(/\D/g, '').length === 11)
                }
                retained={preview.data.items
                  .filter((i) =>
                    i.tax?.components.some(
                      (c) => c.tax === 'icms' && c.code === '500',
                    ),
                  )
                  .map((i) => ({
                    id: i.id,
                    name: i.product.sku + ' · ' + i.product.name,
                  }))}
                payments={payments}
                base={base}
                scope={key}
                refresh={refresh}
                saleId={saleId}
                destination={preview.variables.destination!}
              />
            )}
          <h3 className="font-semibold">Documentos da venda · Homologação</h3>
          {history.isLoading && <p>Consultando…</p>}
          {history.error && <p role="alert">{explain(history.error)}</p>}
          {history.data?.length === 0 && <p>Nenhum documento arquivado.</p>}
          {!!history.data?.length && (
            <select
              aria-label="Documento arquivado"
              className="w-full rounded-md border p-2"
              value={docId}
              onChange={(e) => select(e.target.value)}
            >
              <option value="">Selecione o documento</option>
              {history.data.map((d) => (
                <option key={d.id} value={d.id}>
                  {d.model} · {d.status} ·{' '}
                  {new Date(d.createdAt).toLocaleString('pt-BR')} · {d.id}
                </option>
              ))}
            </select>
          )}
          {detail.isLoading && <p>Consultando itens…</p>}
          {detail.error && <p role="alert">{explain(detail.error)}</p>}
          {detail.data && <Items data={detail.data.snapshot} saved />}
          {detail.data?.document?.model === 'nfse' && (
            <Declaration
              key={docId}
              base={base}
              refresh={refresh}
              id={docId}
              status={detail.data.document.status}
              regime={detail.data.snapshot.issuer?.regime}
              issue={issue}
              numberId={detail.data.numberId}
              manage={can('fiscal.manage')}
              scope={key}
            />
          )}
          {(detail.data?.document?.model === '65' ||
            detail.data?.document?.model === '55') &&
            detail.data.snapshot.nfe && (
              <>
                <p>
                  Série {detail.data.snapshot.series} · Número{' '}
                  {detail.data.snapshot.number}
                </p>
                {detail.data.document.model === '55' && (
                  <ArchivedBuyer snapshot={detail.data.snapshot} />
                )}
                <SaleDocumentStatus
                  model={detail.data.document.model}
                  key={docId}
                  base={base}
                  scope={key}
                  refresh={refresh}
                  id={docId}
                  status={detail.data.document.status}
                  issue={issue}
                  manage={can('fiscal.manage')}
                  saleId={saleId}
                  cancel={
                    completed && can('fiscal.manage') && can('sales.cancel')
                  }
                />
              </>
            )}
        </>
      )}
    </section>
  );
}
