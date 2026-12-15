/**
 * The end of a sale (06 §8.1): the code, the total and
 * the change, the NFC-e (11 §14), and print (80 mm receipt or A4), WhatsApp and a new sale.
 */
import { useEffect, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { CheckCircle2, FileText, LoaderCircle, MessageCircle, Plus, Printer, ReceiptText } from '@/components/icons';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { DOCUMENT_STATUS_LABEL, type FiscalDocument, type FiscalSettings, isWaiting, NFCE_CHANNELS } from '@/api/fiscal';
import { useAuth } from '@/auth/auth-context';
import { FormAlert } from '@/components/erp/form-alert';
import type { SalesOrder, SalesPrint } from '@/api/sales';
import { formatMoney, formatQuantity, toNumber } from '@/shared/format';
import { openExternalTab } from '@/shared/url';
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
    setLoading(true);
    try {
      await openExternalTab(async () => {
        const data = await api.get<SalesPrint>(`/sales-orders/${encodeURIComponent(orderId)}/print`);
        return whatsappUrl(data);
      });
    } catch (error) {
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

/**
 * The NFC-e of the sale just done: issued at a click, followed while the SEFAZ answers; the 80 mm
 * coupon prints it (number, key and QR code) once authorized. Shown when the NFC-e is on (or the
 * settings are not visible to the user: the API answers).
 */
export function NfceIssue({ order }: { order: SalesOrder }) {
  const { can } = useAuth();
  const [doc, setDoc] = useState<FiscalDocument | null>(null);
  const [error, setError] = useState<string | null>(null);
  const settings = useQuery({
    queryKey: ['fiscal', 'settings'],
    queryFn: ({ signal }) => api.get<FiscalSettings>('/fiscal/settings', undefined, { signal }),
    enabled: can('fiscal.read'),
  });
  const issue = useMutation({
    mutationFn: () => api.post<FiscalDocument>(`/sales-orders/${encodeURIComponent(order.id!)}/nfce`),
    onSuccess: (next) => {
      setError(null);
      setDoc(next);
    },
    onError: (e) => setError(errorMessage(e)),
  });
  // While the SEFAZ answers, asked again every few seconds
  const waiting = doc !== null && isWaiting(doc);
  const docId = doc?.id;
  useEffect(() => {
    if (!waiting || !docId) return;
    const timer = setInterval(() => {
      api.post<FiscalDocument>(`/fiscal-documents/${docId}/refresh`).then(setDoc, () => undefined);
    }, 4000);
    return () => clearInterval(timer);
  }, [waiting, docId]);
  const enabled = can('fiscal.read') ? (settings.data?.nfce.enabled ?? false) : true;
  if (!can('fiscal.issue') || !enabled || !NFCE_CHANNELS.includes(order.channel)) return null;
  const failed = doc && (doc.status === 'rejected' || doc.status === 'error' || doc.status === 'denied');
  return (
    <div className="w-full space-y-2">
      {error && <FormAlert message={error} onClose={() => setError(null)} />}
      {doc && (
        <div className="rounded-lg border border-border p-3 text-start text-sm">
          <div className="flex items-center gap-2 font-medium text-foreground">
            {waiting && <LoaderCircle className="size-4 animate-spin" />}
            NFC-e{doc.number ? ` nº ${doc.number}` : ''}: {DOCUMENT_STATUS_LABEL[doc.status]}
          </div>
          {doc.status === 'authorized' && <p className="text-muted-foreground">Imprima o cupom 80 mm: ele leva a chave e o QR code da NFC-e.</p>}
          {failed &&
            doc.messages.map((message, index) => (
              <p key={index} className="text-destructive">
                {message.code} {message.description}
              </p>
            ))}
        </div>
      )}
      {(!doc || failed) && (
        <Button type="button" variant="outline" className="w-full" disabled={issue.isPending} onClick={() => issue.mutate()}>
          {issue.isPending ? <LoaderCircle className="animate-spin" /> : <ReceiptText />} {doc ? 'Emitir a NFC-e de novo' : 'Emitir NFC-e'}
        </Button>
      )}
    </div>
  );
}

export function SaleDone({ order, onNew }: { order: SalesOrder; onNew: () => void }) {
  const change = toNumber(order.changeAmount);
  return (
    <Card className="w-full max-w-lg">
      <CardContent className="flex flex-col items-center gap-5 py-10 text-center">
        <CheckCircle2 className="size-14 text-green-600" />
        <div>
          <h1 className="text-xl font-semibold text-foreground">Venda concluída</h1>
          <p className="text-sm text-muted-foreground">{order.code}</p>
        </div>
        <div className="grid w-full grid-cols-2 gap-3">
          <div className="rounded-lg bg-muted p-4">
            <div className="text-xs text-muted-foreground">Total</div>
            <div className="text-xl font-semibold text-foreground">{formatMoney(order.total)}</div>
          </div>
          <div className="rounded-lg bg-muted p-4">
            <div className="text-xs text-muted-foreground">Troco</div>
            <div className={`text-xl font-semibold ${change > 0 ? 'text-green-600' : 'text-foreground'}`}>{formatMoney(order.changeAmount)}</div>
          </div>
        </div>
        <NfceIssue order={order} />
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
