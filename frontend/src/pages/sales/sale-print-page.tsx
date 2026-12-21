/**
 * The print of a sale (/print/sales/:id?format=receipt|a4), from GET /sales-orders/{id}/print:
 * the 80 mm receipt of the thermal printer or the A4 page. The A4 of a sale (not of a quote) is
 * followed by the contract of sale of the company (04 §8.1), filled by the API, on a page of its
 * own (?contract=0 or the box above the page leaves it out; ?contract=1 puts it on a quote).
 * Outside the layout; the print dialog of the browser opens when it is ready (?auto=0 does not
 * open it, for the tests).
 */
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Printer } from '@/components/icons';
import { useParams, useSearchParams } from 'react-router';
import { api, errorMessage } from '@/api/client';
import { SALES_STATUS, type PrintParty, type SalesPrint } from '@/api/sales';
import { formatCnpj } from '@/shared/documents';
import { formatCpf, formatDate, formatDateTime, formatMoney, formatPhone, formatQuantity, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Label } from '@/components/ui/label';
import { PrintedContract } from '@/components/erp/contract-text';
import { NfceQrCode } from '@/pages/fiscal/fiscal-document-card';

/** The access key in groups of 4, as the DANFE NFC-e prints it. */
export const keyGroups = (key: string) => key.replace(/(\d{4})(?=\d)/g, '$1 ');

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

/** The opening hours of the store, as typed in its register (one or more lines). */
export function OpeningHours({ hours }: { hours: string | null | undefined }) {
  return hours ? <div className="whitespace-pre-line">Horário: {hours}</div> : null;
}

interface PrintStore {
  address?: string | null;
  phone?: string | null;
  openingHours?: string | null;
}

/** The store's own address and phone, when it has them (the company's are in the header), and its hours. */
export function StorePlace({ store }: { store: PrintStore }) {
  return (
    <>
      {store.address && (
        <div>
          Loja: {store.address}
          {store.phone && ` · ${store.phone}`}
        </div>
      )}
      <OpeningHours hours={store.openingHours} />
    </>
  );
}

export function PrintedSchedule({ order }: { order: SalesPrint['order'] }) {
  const schedule = order.schedule;
  const show = schedule?.length && (order.scheduleApplied || ['draft', 'quote', 'confirmed'].includes(order.status));
  return (
    <>
      {order.conditions?.deliveryDate && <div>Previsão de entrega: {formatDate(order.conditions.deliveryDate)}</div>}
      {!!show && schedule && <div className="my-2 text-xs">
        <strong>{order.scheduleApplied ? 'Parcelamento confirmado' : 'Proposta de parcelamento'} · {schedule[0].name}</strong>
        {schedule.map((due, index) => <div key={index} className="flex justify-between gap-2">
          <span>{index + 1}ª · {formatDate(due.dueDate)}</span><span>{formatMoney(due.amount)}</span>
        </div>)}
      </div>}
    </>
  );
}

function Receipt({ data }: { data: SalesPrint }) {
  const { order } = data;
  const line = <div className="my-1.5 border-t border-dashed border-black" />;
  return (
    <div className="receipt mx-auto w-[72mm] font-mono text-[11px] leading-snug text-black">
      <style>{'@page { size: 80mm auto; margin: 4mm; }'}</style>
      <div className="text-center">
        <Party party={data.company} />
        {data.store.name && <div>Loja: {data.store.name}</div>}
        <StorePlace store={data.store} />
      </div>
      {line}
      <div className="text-center font-semibold">
        {order.status === 'quote' ? 'ORÇAMENTO' : 'COMPROVANTE DE VENDA'} {order.code}
      </div>
      {!data.nfce && <div className="text-center">Não é documento fiscal</div>}
      <div className="text-center">{formatDateTime(order.completedAt ?? order.confirmedAt ?? order.issueDate)}</div>
      {line}
      {order.items.map((item) => (
        <div key={item.line} className="mb-1">
          <div>
            {item.line} {item.description}
          </div>
          <div className="flex justify-between">
            <span>
              {formatQuantity(item.quantity)} {item.unitCode} x {formatMoney(item.unitPrice)}
              {toNumber(item.discountAmount) > 0 && ` -${formatMoney(item.discountAmount)}`}
            </span>
            <span>{formatMoney(item.total)}</span>
          </div>
        </div>
      ))}
      {line}
      <Total label="Subtotal" value={order.subtotal} />
      {toNumber(order.discountAmount) > 0 && <Total label="Descontos" value={`-${order.discountAmount}`} />}
      {toNumber(order.freightAmount) > 0 && <Total label="Frete" value={order.freightAmount} />}
      {toNumber(order.otherAmount) > 0 && <Total label="Outros" value={order.otherAmount} />}
      <div className="flex justify-between text-[13px] font-bold">
        <span>TOTAL</span>
        <span>{formatMoney(order.total)}</span>
      </div>
      <PrintedSchedule order={order} />
      {data.payments.length > 0 && line}
      {data.payments.map((payment, index) => (
        <div key={index}>
          <Total label={payment.installments > 1 ? `${payment.method} ${payment.installments}x` : payment.method} value={payment.amount} />
          {payment.receivedAmount && <Total label="  Recebido" value={payment.receivedAmount} />}
        </div>
      ))}
      {toNumber(order.changeAmount) > 0 && <Total label="Troco" value={order.changeAmount} />}
      {data.customer && (
        <>
          {line}
          <div>Cliente: {data.customer.name}</div>
          {doc(data.customer.document) && <div>{doc(data.customer.document)}</div>}
        </>
      )}
      {data.nfce && (
        <>
          {line}
          <div className="text-center">
            <div className="font-semibold">
              NFC-e nº {data.nfce.number} Série {data.nfce.series}
            </div>
            {data.nfce.authorizedAt && <div>Autorizada em {formatDateTime(data.nfce.authorizedAt)}</div>}
            {data.nfce.environment === 'homologacao' && <div className="font-semibold">EMITIDA EM HOMOLOGAÇÃO - SEM VALOR FISCAL</div>}
            {data.nfce.contingency && <div className="font-semibold">EMITIDA EM CONTINGÊNCIA</div>}
            {data.nfce.consultUrl && <div className="break-all">Consulte pela chave de acesso em {data.nfce.consultUrl}</div>}
            {data.nfce.accessKey && <div className="break-all">{keyGroups(data.nfce.accessKey)}</div>}
            {data.nfce.qrCode && (
              <div className="mt-1 flex justify-center">
                <NfceQrCode value={data.nfce.qrCode} size={140} />
              </div>
            )}
          </div>
        </>
      )}
      {line}
      <div className="text-center">Obrigado pela preferência!</div>
    </div>
  );
}

function Total({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex justify-between">
      <span className="whitespace-pre">{label}</span>
      <span>{formatMoney(value)}</span>
    </div>
  );
}

function A4({ data, withContract }: { data: SalesPrint; withContract: boolean }) {
  const { order } = data;
  const quote = order.status === 'quote';
  return (
    <div className="mx-auto max-w-[190mm] text-[12px] leading-relaxed text-black">
      <style>{'@page { size: A4; margin: 12mm; }'}</style>
      <header className="flex items-start justify-between gap-6 border-b-2 border-black pb-3">
        <div>
          <Party party={data.company} />
          <StorePlace store={data.store} />
        </div>
        <div className="text-end">
          <div className="text-lg font-bold">{quote ? 'Orçamento' : 'Pedido de venda'}</div>
          <div className="text-base font-semibold">{order.code}</div>
          <div>Emissão: {formatDate(order.issueDate)}</div>
          {quote && order.validUntil && <div>Válido até: {formatDate(order.validUntil)}</div>}
          <div>Situação: {SALES_STATUS[order.status]}</div>
        </div>
      </header>

      <section className="mt-3 rounded border border-black/40 p-3">
        <div className="mb-1 text-[11px] font-semibold uppercase">Cliente</div>
        {data.customer ? <Party party={data.customer} /> : <div>Consumidor final</div>}
      </section>

      <table className="mt-4 w-full border-collapse">
        <thead>
          <tr className="border-b border-black text-start text-[11px] uppercase">
            <th className="py-1 text-start">#</th>
            <th className="py-1 text-start">Descrição</th>
            <th className="py-1 text-end">Qtd.</th>
            <th className="py-1 text-end">Preço</th>
            <th className="py-1 text-end">Desconto</th>
            <th className="py-1 text-end">Total</th>
          </tr>
        </thead>
        <tbody>
          {order.items.map((item) => (
            <tr key={item.line} className="border-b border-black/20">
              <td className="py-1">{item.line}</td>
              <td className="py-1">{item.description}</td>
              <td className="py-1 text-end">
                {formatQuantity(item.quantity)} {item.unitCode}
              </td>
              <td className="py-1 text-end">{formatMoney(item.unitPrice)}</td>
              <td className="py-1 text-end">{toNumber(item.discountAmount) > 0 ? formatMoney(item.discountAmount) : '—'}</td>
              <td className="py-1 text-end">{formatMoney(item.total)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <div className="mt-3 flex justify-between gap-8">
        <div className="max-w-[55%] space-y-2">
          <PrintedSchedule order={order} />
          {data.payments.length > 0 && (
            <div>
              <div className="text-[11px] font-semibold uppercase">Pagamento</div>
              {data.payments.map((payment, index) => (
                <div key={index}>
                  {payment.method}
                  {payment.installments > 1 && ` em ${payment.installments}x`}: {formatMoney(payment.amount)}
                </div>
              ))}
            </div>
          )}
          {order.notes && (
            <div>
              <div className="text-[11px] font-semibold uppercase">Observações</div>
              <div className="whitespace-pre-line">{order.notes}</div>
            </div>
          )}
        </div>
        <div className="w-64 space-y-0.5">
          <Total label="Subtotal" value={order.subtotal} />
          {toNumber(order.discountAmount) > 0 && <Total label="Descontos" value={`-${order.discountAmount}`} />}
          {toNumber(order.freightAmount) > 0 && <Total label="Frete" value={order.freightAmount} />}
          {toNumber(order.otherAmount) > 0 && <Total label="Outros" value={order.otherAmount} />}
          <div className="flex justify-between border-t border-black pt-1 text-sm font-bold">
            <span>Total</span>
            <span>{formatMoney(order.total)}</span>
          </div>
        </div>
      </div>
      <p className="mt-2 text-end italic">({data.totalInWords})</p>

      <footer className="mt-16 grid grid-cols-2 gap-16 text-center">
        <div className="border-t border-black pt-1">{data.company.name}</div>
        <div className="border-t border-black pt-1">{data.customer?.name ?? 'Cliente'}</div>
      </footer>
      <p className="mt-6 text-center text-[10px] text-black/60">Documento sem valor fiscal.</p>

      {withContract && (
        <PrintedContract
          name={data.contract.name}
          body={data.contract.body}
          reference={`${quote ? 'Orçamento' : 'Pedido de venda'} ${order.code}`}
          company={data.company.name}
          customer={data.customer?.name ?? 'Cliente'}
        />
      )}
    </div>
  );
}

export function SalePrintPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const format = params.get('format') === 'a4' ? 'a4' : 'receipt';
  const [contractChoice, setContractChoice] = useState<boolean | null>(params.has('contract') ? params.get('contract') !== '0' : null);
  const query = useQuery({
    queryKey: ['sales-orders', 'print', id],
    queryFn: ({ signal }) => api.get<SalesPrint>(`/sales-orders/${id}/print`, undefined, { signal }),
  });

  useEffect(() => {
    document.title = query.data ? `${query.data.order.code}` : 'Impressão';
    if (query.data && params.get('auto') !== '0') {
      const timer = setTimeout(() => window.print(), 300);
      return () => clearTimeout(timer);
    }
  }, [query.data, params]);

  if (query.isLoading) return <p className="p-6 text-sm">Carregando…</p>;
  if (query.error || !query.data) return <p className="p-6 text-sm text-destructive">{errorMessage(query.error)}</p>;
  // A sale prints its contract; a quote, only when asked
  const withContract = contractChoice ?? query.data.order.status !== 'quote';
  return (
    <div className="min-h-screen w-full min-w-0 bg-white py-6 print:py-0">
      <div className="mb-4 flex items-center justify-center gap-4 print:hidden">
        <Button type="button" onClick={() => window.print()}>
          <Printer /> Imprimir
        </Button>
        {format === 'a4' && (
          <div className="flex items-center gap-2">
            <Checkbox id="with-contract" checked={withContract} onCheckedChange={(checked) => setContractChoice(checked === true)} />
            <Label htmlFor="with-contract">Com o contrato</Label>
          </div>
        )}
      </div>
      {format === 'a4' ? <A4 data={query.data} withContract={withContract} /> : <Receipt data={query.data} />}
    </div>
  );
}
