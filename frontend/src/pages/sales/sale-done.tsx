/**
 * The end of a sale (06 §8.1, checkout/order-placed of the template): the code, the total and
 * the change, and print (80 mm receipt or A4), WhatsApp and a new sale.
 */
import { useState } from 'react';
import { CheckCircle2, FileText, LoaderCircle, MessageCircle, Plus, Printer } from 'lucide-react';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import type { SalesOrder, SalesPrint } from '@/api/sales';
import { formatMoney, formatQuantity, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Kbd } from '@/components/ui/kbd';

export type PrintFormat = 'receipt' | 'a4';

export const printUrl = (id: string, format: PrintFormat) => `/print/sales/${id}?format=${format}`;

export function openPrint(id: string, format: PrintFormat) {
  window.open(printUrl(id, format), '_blank', 'noopener');
}

/** The summary of the sale for WhatsApp (*bold* of WhatsApp). */
export function whatsappText(data: SalesPrint): string {
  const order = data.order;
  const lines = [
    `*${data.store.name || data.company.name}*`,
    `Pedido ${order.code}`,
    '',
    ...order.items.map((item) => `${formatQuantity(item.quantity)} x ${item.description} — ${formatMoney(item.total)}`),
    '',
  ];
  if (toNumber(order.discountAmount) > 0) lines.push(`Desconto: ${formatMoney(order.discountAmount)}`);
  lines.push(`*Total: ${formatMoney(order.total)}*`);
  if (data.payments.length) lines.push(`Pagamento: ${data.payments.map((payment) => (payment.installments > 1 ? `${payment.method} ${payment.installments}x` : payment.method)).join(', ')}`);
  lines.push('', 'Obrigado pela preferência!');
  return lines.join('\n');
}

/** wa.me with the phone of the customer (55 + DDD + number) when there is one. */
export function whatsappUrl(data: SalesPrint): string {
  const digits = (data.customer?.phone ?? '').replace(/\D/g, '');
  const phone = digits.length >= 10 ? (digits.startsWith('55') && digits.length > 11 ? digits : `55${digits}`) : '';
  return `https://wa.me/${phone}?text=${encodeURIComponent(whatsappText(data))}`;
}

export function WhatsAppButton({ orderId, variant = 'outline' }: { orderId: string; variant?: 'outline' | 'ghost' }) {
  const [loading, setLoading] = useState(false);
  const send = async () => {
    // Opened before the await: a popup after it is blocked by the browser
    const tab = window.open('', '_blank');
    setLoading(true);
    try {
      const data = await api.get<SalesPrint>(`/sales-orders/${orderId}/print`);
      if (tab) tab.location.href = whatsappUrl(data);
    } catch (error) {
      tab?.close();
      toast.error(errorMessage(error));
    } finally {
      setLoading(false);
    }
  };
  return (
    <Button type="button" variant={variant} onClick={send} disabled={loading}>
      {loading ? <LoaderCircle className="animate-spin" /> : <MessageCircle />} WhatsApp
    </Button>
  );
}

export function SaleDone({ order, onNew }: { order: SalesOrder; onNew: () => void }) {
  const change = toNumber(order.changeAmount);
  return (
    <Card className="w-full max-w-lg">
      <CardContent className="flex flex-col items-center gap-5 py-10 text-center">
        <CheckCircle2 className="size-14 text-green-600" />
        <div>
          <h1 className="text-xl font-semibold text-mono">Venda concluída</h1>
          <p className="text-sm text-muted-foreground">{order.code}</p>
        </div>
        <div className="grid w-full grid-cols-2 gap-3">
          <div className="rounded-lg bg-muted p-4">
            <div className="text-xs text-muted-foreground">Total</div>
            <div className="text-xl font-semibold text-mono">{formatMoney(order.total)}</div>
          </div>
          <div className="rounded-lg bg-muted p-4">
            <div className="text-xs text-muted-foreground">Troco</div>
            <div className={`text-xl font-semibold ${change > 0 ? 'text-green-600' : 'text-mono'}`}>{formatMoney(order.changeAmount)}</div>
          </div>
        </div>
        <div className="flex flex-wrap justify-center gap-2">
          <Button type="button" variant="outline" onClick={() => openPrint(order.id!, 'receipt')}>
            <Printer /> Cupom 80 mm
          </Button>
          <Button type="button" variant="outline" onClick={() => openPrint(order.id!, 'a4')}>
            <FileText /> A4
          </Button>
          <WhatsAppButton orderId={order.id!} />
        </div>
        <Button type="button" size="lg" className="w-full" onClick={onNew} autoFocus>
          <Plus /> Nova venda <Kbd className="ms-1 bg-primary-foreground/20 text-primary-foreground">Enter</Kbd>
        </Button>
      </CardContent>
    </Card>
  );
}
