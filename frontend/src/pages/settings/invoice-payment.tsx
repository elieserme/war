/**
 * The payment of an open invoice by the Checkout Transparente of Mercado Pago (10 §3.4): the
 * Payment Brick (card or Pix) inside the page. The card is typed in the fields of Mercado Pago,
 * which give a token; the API makes the payment with the total of the invoice. A Pix shows its
 * QR code and the page asks the API every few seconds until it is paid.
 */
import { useEffect, useMemo, useRef, useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { formatDateTime, formatMoney } from '@/shared/format';
import { initMercadoPago, Payment } from '@mercadopago/sdk-react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Check, Copy, CreditCard, LoaderCircle } from '@/components/icons';
import { useTheme } from 'next-themes';
import { toast } from 'sonner';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Skeleton } from '@/components/ui/skeleton';
import { FormAlert } from '@/components/erp/form-alert';
import type { Invoice } from './billing-page';

export interface PaymentView {
  id: string;
  status: string;
  statusDetail: string;
  paymentMethod: string;
  pix: {
    qrCode: string;
    qrCodeBase64: string;
    ticketUrl: string;
    expiresAt: string | null;
  } | null;
}

interface Checkout {
  publicKey: string;
  amount: string;
  payerEmail: string;
  pending: PaymentView | null;
}

/** The body of POST /payments from what the Brick submits (card: its token; Pix: the payer) */
export function paymentBody(
  selected: string,
  formData: {
    payment_method_id?: string;
    token?: string;
    issuer_id?: string | number;
    payer?: {
      email?: string;
      identification?: { type?: string; number?: string };
    };
  },
) {
  const identification = formData.payer?.identification?.number
    ? {
        type: formData.payer.identification.type ?? 'CPF',
        number: formData.payer.identification.number,
      }
    : undefined;
  const payer = { email: formData.payer?.email || undefined, identification };
  if (selected === 'bank_transfer' || formData.payment_method_id === 'pix') {
    return { paymentMethodId: 'pix', payer };
  }
  return {
    paymentMethodId: formData.payment_method_id,
    token: formData.token,
    issuerId: formData.issuer_id ? String(formData.issuer_id) : undefined,
    payer,
  };
}

let initialized: string | null = null;
function initialize(publicKey: string) {
  if (initialized === publicKey) return;
  initMercadoPago(publicKey, { locale: 'pt-BR' });
  initialized = publicKey;
}

/** The QR code of a Pix, its code to copy, and the wait for the payment */
function PixPanel({
  invoice,
  payment,
  onPaid,
}: {
  invoice: Invoice;
  payment: PaymentView;
  onPaid: () => void;
}) {
  const [copied, setCopied] = useState(false);
  const pix = payment.pix!;
  const status = useQuery({
    queryKey: ['pix', payment.id],
    queryFn: () =>
      api.post<{ status: string; paymentStatus: string }>(
        `/billing/invoices/${invoice.id}/confirm`,
        {
          paymentId: payment.id,
        },
      ),
    refetchInterval: (query) =>
      query.state.data?.status === 'paid' ? false : 5000,
  });
  const paid = status.data?.status === 'paid';
  useEffect(() => {
    if (paid) onPaid();
  }, [paid, onPaid]);
  const copy = async () => {
    await navigator.clipboard.writeText(pix.qrCode);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };
  return (
    <div className="flex flex-col items-center gap-4 text-center">
      <img
        src={`data:image/png;base64,${pix.qrCodeBase64}`}
        alt="QR code do Pix"
        className="size-56 rounded-md border bg-white p-2"
      />
      <p className="text-sm text-muted-foreground">
        Abra o app do banco, escolha Pix e leia o QR code, ou copie o código
        abaixo.
        {pix.expiresAt && <> Vale até {formatDateTime(pix.expiresAt)}.</>}
      </p>
      <div className="flex w-full gap-2">
        <input
          readOnly
          value={pix.qrCode}
          aria-label="Pix copia e cola"
          className="min-w-0 flex-1 truncate rounded-md border bg-muted px-3 font-mono text-xs"
          onFocus={(e) => e.target.select()}
        />
        <Button type="button" variant="outline" onClick={copy}>
          {copied ? <Check /> : <Copy />} {copied ? 'Copiado' : 'Copiar'}
        </Button>
      </div>
      <p className="flex items-center gap-2 text-sm text-muted-foreground">
        <LoaderCircle className="size-4 animate-spin" /> Aguardando o pagamento…
      </p>
    </div>
  );
}

/** Pay the open invoice: the Brick, or the Pix waiting */
export function InvoicePaymentDialog({
  invoice,
  onClose,
}: {
  invoice: Invoice;
  onClose: () => void;
}) {
  const queryClient = useQueryClient();
  const { resolvedTheme } = useTheme();
  const [pix, setPix] = useState<PaymentView | null>(null);
  const [newPayment, setNewPayment] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const key = useRef<string>(crypto.randomUUID());
  const checkout = useQuery({
    queryKey: ['checkout', invoice.id],
    queryFn: () =>
      api.get<Checkout>(`/billing/invoices/${invoice.id}/checkout`),
    gcTime: 0,
    staleTime: Infinity,
  });
  const waiting = pix ?? (newPayment ? null : (checkout.data?.pending ?? null));

  const done = useMemo(
    () => () => {
      toast.success('Pagamento confirmado. Obrigado!');
      queryClient.invalidateQueries({ queryKey: ['subscription'] });
      queryClient.invalidateQueries({ queryKey: ['billing-invoices'] });
      onClose();
    },
    [queryClient, onClose],
  );

  const publicKey = checkout.data?.publicKey;
  useEffect(() => {
    if (publicKey) initialize(publicKey);
  }, [publicKey]);

  const submit = async ({
    selectedPaymentMethod,
    formData,
  }: {
    selectedPaymentMethod: string;
    formData: object;
  }) => {
    setError(null);
    try {
      const result = await api.post<{ payment: PaymentView }>(
        `/billing/invoices/${invoice.id}/payments`,
        paymentBody(selectedPaymentMethod, formData),
        { headers: { 'X-Idempotency-Key': key.current } },
      );
      const payment = result.payment;
      if (payment.status === 'approved') {
        done();
      } else if (payment.pix) {
        setPix(payment);
      } else {
        toast.info(
          'Pagamento em análise: a fatura é baixada assim que o Mercado Pago aprovar.',
        );
        queryClient.invalidateQueries({ queryKey: ['billing-invoices'] });
        onClose();
      }
    } catch (e) {
      // A card refused can be tried again (another key: another payment)
      if (e instanceof ApiError && e.code === 'payment_rejected')
        key.current = crypto.randomUUID();
      setError(errorMessage(e));
      throw e;
    }
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="max-h-[92vh] overflow-y-auto sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Pagar a fatura {invoice.number}</DialogTitle>
          <DialogDescription>
            {formatMoney(invoice.total)} · plano {invoice.plan.name}
          </DialogDescription>
        </DialogHeader>
        {checkout.isError && (
          <FormAlert message={errorMessage(checkout.error)} />
        )}
        {error && <FormAlert message={error} />}
        {checkout.isLoading && <Skeleton className="h-72 w-full" />}
        {checkout.data &&
          (waiting?.pix ? (
            <>
              <PixPanel invoice={invoice} payment={waiting} onPaid={done} />
              <Button
                variant="ghost"
                className="self-center"
                onClick={() => {
                  setPix(null);
                  setNewPayment(true);
                }}
              >
                <CreditCard /> Pagar com cartão
              </Button>
            </>
          ) : (
            <Payment
              initialization={{
                amount: Number(checkout.data.amount),
                payer: { email: checkout.data.payerEmail },
              }}
              customization={{
                paymentMethods: {
                  creditCard: 'all',
                  debitCard: 'all',
                  bankTransfer: 'all',
                  maxInstallments: 1,
                },
                visual: {
                  style: {
                    theme: resolvedTheme === 'dark' ? 'dark' : 'default',
                  },
                },
              }}
              locale="pt-BR"
              onSubmit={submit}
              onError={(e) => console.error('Payment Brick', e)}
            />
          ))}
      </DialogContent>
    </Dialog>
  );
}
