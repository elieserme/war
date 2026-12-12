/**
 * The print of a purchase order (/print/purchase-orders/:id), from GET
 * /purchase-orders/{id}/print (04 §11.5): the A4 page sent to the supplier (printed or saved
 * as PDF by the browser). Outside the layout; the print dialog opens when it is ready (?auto=0
 * does not open it, for the tests).
 */
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Printer } from '@/components/icons';
import { useParams, useSearchParams } from 'react-router-dom';
import { api, errorMessage } from '@/api/client';
import { ORDER_STATUS } from '@/api/purchases';
import type { Schema } from '@/api/types';
import { formatCnpj } from '@/shared/documents';
import { formatCpf, formatDate, formatMoney, formatPhone, formatQuantity, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';

export type PurchasePrint = Schema<'PurchasePrint'>;
type Party = NonNullable<PurchasePrint['supplier']>;

const doc = (document: string | null | undefined) => (!document ? null : document.length === 11 ? `CPF ${formatCpf(document)}` : `CNPJ ${formatCnpj(document)}`);

function PartyLines({ party }: { party: Party | PurchasePrint['company'] }) {
  return (
    <>
      <div className="font-semibold">{party.name}</div>
      {doc(party.document) && <div>{doc(party.document)}</div>}
      {party.address && <div>{party.address}</div>}
      {(party.phone || party.email) && <div>{[party.phone && formatPhone(party.phone), party.email].filter(Boolean).join(' · ')}</div>}
    </>
  );
}

function Total({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex justify-between">
      <span>{label}</span>
      <span>{formatMoney(value)}</span>
    </div>
  );
}

export function PurchaseOrderSheet({ data }: { data: PurchasePrint }) {
  const { order } = data;
  return (
    <div className="mx-auto max-w-[190mm] text-[12px] leading-relaxed text-black">
      <style>{'@page { size: A4; margin: 12mm; }'}</style>
      <header className="flex items-start justify-between gap-6 border-b-2 border-black pb-3">
        <div>
          <PartyLines party={data.company} />
          {data.store.name && <div>Loja: {data.store.name}</div>}
        </div>
        <div className="text-end">
          <div className="text-lg font-bold">Pedido de compra</div>
          <div className="text-base font-semibold">{order.code}</div>
          <div>Emissão: {formatDate(order.issueDate)}</div>
          {order.expectedDate && <div>Entrega prevista: {formatDate(order.expectedDate)}</div>}
          <div>Situação: {ORDER_STATUS[order.status]}</div>
        </div>
      </header>

      <section className="mt-3 rounded border border-black/40 p-3">
        <div className="mb-1 text-[11px] font-semibold uppercase">Fornecedor</div>
        {data.supplier ? <PartyLines party={data.supplier} /> : <div>—</div>}
      </section>

      <table className="mt-4 w-full border-collapse">
        <thead>
          <tr className="border-b border-black text-[11px] uppercase">
            <th className="py-1 text-start">#</th>
            <th className="py-1 text-start">Descrição</th>
            <th className="py-1 text-start">Cód. fornecedor</th>
            <th className="py-1 text-end">Qtd.</th>
            <th className="py-1 text-end">Custo unit.</th>
            <th className="py-1 text-end">Desconto</th>
            <th className="py-1 text-end">Total</th>
          </tr>
        </thead>
        <tbody>
          {order.items.map((item) => (
            <tr key={item.line} className="border-b border-black/20">
              <td className="py-1">{item.line}</td>
              <td className="py-1">{item.description}</td>
              <td className="py-1">{item.supplierSku ?? '—'}</td>
              <td className="py-1 text-end">{formatQuantity(item.quantity)}</td>
              <td className="py-1 text-end">{formatMoney(item.unitCost)}</td>
              <td className="py-1 text-end">{toNumber(item.discountAmount) > 0 ? formatMoney(item.discountAmount) : '—'}</td>
              <td className="py-1 text-end">{formatMoney(item.total)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <div className="mt-3 flex justify-between gap-8">
        <div className="max-w-[55%] space-y-2">
          {data.paymentTerm && (
            <div>
              <div className="text-[11px] font-semibold uppercase">Condição de pagamento</div>
              <div>{data.paymentTerm}</div>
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
          {toNumber(order.otherCosts) > 0 && <Total label="Outros custos" value={order.otherCosts} />}
          <div className="flex justify-between border-t border-black pt-1 text-sm font-bold">
            <span>Total</span>
            <span>{formatMoney(order.total)}</span>
          </div>
        </div>
      </div>
      <p className="mt-2 text-end italic">({data.totalInWords})</p>

      <footer className="mt-16 grid grid-cols-2 gap-16 text-center">
        <div className="border-t border-black pt-1">{data.company.name}</div>
        <div className="border-t border-black pt-1">{data.supplier?.name ?? 'Fornecedor'}</div>
      </footer>
      <p className="mt-6 text-center text-[10px] text-black/60">Documento sem valor fiscal.</p>
    </div>
  );
}

export function PurchasePrintPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const query = useQuery({
    queryKey: ['purchase-orders', 'print', id],
    queryFn: ({ signal }) => api.get<PurchasePrint>(`/purchase-orders/${id}/print`, undefined, { signal }),
  });

  useEffect(() => {
    document.title = query.data ? query.data.order.code ?? 'Pedido de compra' : 'Impressão';
    if (query.data && params.get('auto') !== '0') {
      const timer = setTimeout(() => window.print(), 300);
      return () => clearTimeout(timer);
    }
  }, [query.data, params]);

  if (query.isLoading) return <p className="p-6 text-sm">Carregando…</p>;
  if (query.error || !query.data) return <p className="p-6 text-sm text-destructive">{errorMessage(query.error)}</p>;
  return (
    <div className="min-h-screen w-full min-w-0 bg-white py-6 print:py-0">
      <div className="mb-4 flex items-center justify-center gap-4 print:hidden">
        <Button type="button" onClick={() => window.print()}>
          <Printer /> Imprimir
        </Button>
      </div>
      <PurchaseOrderSheet data={query.data} />
    </div>
  );
}
