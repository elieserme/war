/**
 * The print of a service order (/print/service-orders/:id, A4) from GET /service-orders/{id}/print:
 * the receipt of the equipment when it is left and the report when it is delivered, followed by
 * the contract of provision of services of the company (04 §8.1) on a page of its own, filled by
 * the API, for the customer to sign (?contract=0, or the box above the page, leaves it out). The
 * print dialog opens when it is ready (?auto=0 does not open it).
 */
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Printer } from '@/components/icons';
import { useParams, useSearchParams } from 'react-router-dom';
import { api, errorMessage } from '@/api/client';
import { LOCATIONS, PRIORITY_LABEL, type ServiceOrderPrint, STATUS_LABEL } from '@/api/service-orders';
import type { PrintParty } from '@/api/sales';
import { OpeningHours } from '@/pages/sales/sale-print-page';
import { formatCnpj } from '@/shared/documents';
import { formatCpf, formatDate, formatDateTime, formatMoney, formatPhone, formatQuantity, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Label } from '@/components/ui/label';
import { PrintedContract } from '@/components/erp/contract-text';

const doc = (document: string | null | undefined) => (!document ? null : document.length === 11 ? `CPF ${formatCpf(document)}` : `CNPJ ${formatCnpj(document)}`);

function Party({ party }: { party: PrintParty }) {
  return (
    <>
      <div className="font-semibold">{party.name}</div>
      {doc(party.document) && <div>{doc(party.document)}</div>}
      {party.address && <div>{party.address}</div>}
      {(party.phone || party.email) && <div>{[party.phone && formatPhone(party.phone), party.email].filter(Boolean).join(' · ')}</div>}
    </>
  );
}

function Section({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <section className="mt-3 rounded border border-black/40 p-3">
      <div className="mb-1 text-[11px] font-semibold uppercase">{title}</div>
      {children}
    </section>
  );
}

function Signature({ url, label }: { url: string | null; label: string }) {
  return (
    <div className="text-center">
      <div className="flex h-16 items-end justify-center">{url && <img src={url} alt="" className="max-h-16" />}</div>
      <div className="border-t border-black pt-1">{label}</div>
    </div>
  );
}

export function ServiceOrderPrintPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const [withContract, setWithContract] = useState(params.get('contract') !== '0');
  const query = useQuery({
    queryKey: ['service-orders', 'print', id],
    queryFn: ({ signal }) => api.get<ServiceOrderPrint>(`/service-orders/${id}/print`, undefined, { signal }),
  });

  useEffect(() => {
    document.title = query.data ? `OS ${query.data.order.code}` : 'Impressão';
    if (query.data && params.get('auto') !== '0') {
      const timer = setTimeout(() => window.print(), 300);
      return () => clearTimeout(timer);
    }
  }, [query.data, params]);

  if (query.isLoading) return <p className="p-6 text-sm">Carregando…</p>;
  if (query.error || !query.data) return <p className="p-6 text-sm text-destructive">{errorMessage(query.error)}</p>;
  const { order, company, customer, store, contract } = query.data;
  const customerName = customer?.name ?? order.contactName ?? 'Cliente';

  return (
    <div className="min-h-screen w-full min-w-0 bg-white py-6 print:py-0">
      <div className="mb-4 flex items-center justify-center gap-4 print:hidden">
        <Button type="button" onClick={() => window.print()}>
          <Printer /> Imprimir
        </Button>
        <div className="flex items-center gap-2">
          <Checkbox id="with-contract" checked={withContract} onCheckedChange={(checked) => setWithContract(checked === true)} />
          <Label htmlFor="with-contract">Com o contrato</Label>
        </div>
      </div>
      <div className="mx-auto max-w-[190mm] text-[12px] leading-relaxed text-black">
        <style>{'@page { size: A4; margin: 12mm; }'}</style>
        <header className="flex items-start justify-between gap-6 border-b-2 border-black pb-3">
          <div>
            <Party party={company} />
            <OpeningHours hours={store.openingHours} />
          </div>
          <div className="text-end">
            <div className="text-lg font-bold">Ordem de serviço</div>
            <div className="text-base font-semibold">{order.code}</div>
            <div>Abertura: {formatDateTime(order.openedAt)}</div>
            {order.promisedAt && <div>Previsão: {formatDateTime(order.promisedAt)}</div>}
            <div>
              Situação: {STATUS_LABEL[order.status]} · Prioridade: {PRIORITY_LABEL[order.priority]}
            </div>
          </div>
        </header>

        <Section title="Cliente">
          {customer ? <Party party={customer} /> : <div>{order.contactName}</div>}
          {order.contactName && customer?.name !== order.contactName && <div>Contato: {order.contactName}</div>}
          {order.contactPhone && <div>Telefone: {formatPhone(order.contactPhone)}</div>}
          <div>Atendimento: {LOCATIONS.find((item) => item.value === order.serviceLocation)?.label}</div>
        </Section>

        {order.equipments.map((equipment, index) => (
          <Section key={equipment.id ?? index} title={`Equipamento${order.equipments.length > 1 ? ` ${index + 1}` : ''}`}>
            <div className="font-semibold">{[equipment.equipmentType, equipment.brand, equipment.model].filter(Boolean).join(' · ')}</div>
            <div className="grid grid-cols-2 gap-x-6">
              {equipment.serialNumber && <div>Série: {equipment.serialNumber}</div>}
              {equipment.imei && <div>IMEI: {equipment.imei}</div>}
              {equipment.accessories && <div className="col-span-2">Acessórios: {equipment.accessories}</div>}
              {equipment.condition && <div className="col-span-2">Estado: {equipment.condition}</div>}
            </div>
          </Section>
        ))}

        <Section title="Problema relatado">
          <div className="whitespace-pre-line">{order.reportedIssue}</div>
          {order.diagnosis && (
            <>
              <div className="mt-2 text-[11px] font-semibold uppercase">Diagnóstico</div>
              <div className="whitespace-pre-line">{order.diagnosis}</div>
            </>
          )}
          {order.solution && (
            <>
              <div className="mt-2 text-[11px] font-semibold uppercase">Solução</div>
              <div className="whitespace-pre-line">{order.solution}</div>
            </>
          )}
        </Section>

        {order.answers?.length > 0 && (
          <Section title="Questionário">
            <div className="grid grid-cols-2 gap-x-6 gap-y-1">
              {order.answers.map((answer) => (
                <div key={answer.id ?? answer.questionId}>
                  {answer.question}: <span className="font-semibold">{answer.answer}</span>
                </div>
              ))}
            </div>
          </Section>
        )}

        {order.items.length > 0 && (
          <table className="mt-4 w-full border-collapse">
            <thead>
              <tr className="border-b border-black text-[11px] uppercase">
                <th className="py-1 text-start">Peça / serviço</th>
                <th className="py-1 text-end">Qtd.</th>
                <th className="py-1 text-end">Preço</th>
                <th className="py-1 text-end">Desconto</th>
                <th className="py-1 text-end">Total</th>
              </tr>
            </thead>
            <tbody>
              {order.items.map((item) => (
                <tr key={item.id ?? item.line} className="border-b border-black/20">
                  <td className="py-1">{item.description}</td>
                  <td className="py-1 text-end">{formatQuantity(item.quantity)}</td>
                  <td className="py-1 text-end">{formatMoney(item.unitPrice)}</td>
                  <td className="py-1 text-end">{toNumber(item.discountAmount) > 0 ? formatMoney(item.discountAmount) : '—'}</td>
                  <td className="py-1 text-end">{formatMoney(item.total)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}

        <div className="mt-3 flex justify-end">
          <div className="w-64 space-y-0.5">
            <div className="flex justify-between">
              <span>Peças</span>
              <span>{formatMoney(order.subtotalProducts)}</span>
            </div>
            <div className="flex justify-between">
              <span>Serviços</span>
              <span>{formatMoney(order.subtotalServices)}</span>
            </div>
            {toNumber(order.discountAmount) > 0 && (
              <div className="flex justify-between">
                <span>Desconto</span>
                <span>− {formatMoney(order.discountAmount)}</span>
              </div>
            )}
            <div className="flex justify-between border-t border-black pt-1 text-sm font-bold">
              <span>Total</span>
              <span>{formatMoney(order.total)}</span>
            </div>
          </div>
        </div>
        <p className="mt-1 text-end italic">({query.data.totalInWords})</p>

        {order.customerNotes && (
          <Section title="Observações">
            <div className="whitespace-pre-line">{order.customerNotes}</div>
          </Section>
        )}

        <p className="mt-4 text-[11px]">
          Garantia de {order.warrantyDays} dias{order.warrantyUntil ? `, até ${formatDate(order.warrantyUntil)},` : ' a partir da conclusão,'} sobre o serviço executado e as peças trocadas. Equipamentos não
          retirados em até 90 dias após o aviso de conclusão podem ser descartados conforme a lei. Apresente esta ordem na retirada.
        </p>

        <footer className="mt-10 grid grid-cols-2 gap-16">
          <Signature url={order.technicianSignatureUrl} label={company.name} />
          <Signature url={order.customerSignatureUrl} label={customerName} />
        </footer>
        <p className="mt-6 text-center text-[10px] text-black/60">Documento sem valor fiscal.</p>

        {withContract && (
          <PrintedContract name={contract.name} body={contract.body} reference={`Ordem de serviço ${order.code}`} company={company.name} customer={customerName} />
        )}
      </div>
    </div>
  );
}
