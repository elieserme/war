import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { formatDate, formatMoney } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { FormAlert } from '@/components/erp/form-alert';

export type SeatQuote = {
  quantity: number;
  annualUnitPrice: string;
  total: string;
  activationDate: string;
  renewalDate: string;
  cycleStart: string;
  cycleDays: number;
  remainingDays: number;
};
type Receipt = SeatQuote & { operationId: string; invoiceId: string | null };
const path = '/billing/annual-seats';
type Pending = { operationId: string; quote: SeatQuote };

function recover(key: string): Pending | null {
  try {
    const stored = JSON.parse(
      sessionStorage.getItem(key) ?? 'null',
    ) as Pending | null;
    if (
      !stored ||
      typeof stored.operationId !== 'string' ||
      !Number.isSafeInteger(stored.quote.quantity)
    )
      return null;
    return stored;
  } catch {
    return null;
  }
}

export function AnnualSeats({
  initial,
  payer,
  storageKey,
  onConfirmed,
}: {
  initial: SeatQuote;
  payer: string;
  storageKey: string;
  onConfirmed?: () => void;
}) {
  const [pending] = useState(() => recover(storageKey));
  const [quantity, setQuantity] = useState(
    String(pending?.quote.quantity ?? 1),
  );
  const [quote, setQuote] = useState<SeatQuote | null>(
    pending?.quote ?? initial,
  );
  const [review, setReview] = useState<string | null>(
    pending?.operationId ?? null,
  );
  const [receipt, setReceipt] = useState<Receipt | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [uncertain, setUncertain] = useState(!!pending);
  const valid = /^[1-9]\d*$/.test(quantity) && Number(quantity) <= 2147483647;

  async function simulate() {
    if (!valid || busy || review) return;
    setBusy(true);
    setError('');
    try {
      setQuote(
        await api.get<SeatQuote>(path + '/quote', {
          quantity: Number(quantity),
        }),
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function confirm() {
    if (!quote || !review || busy) return;
    try {
      sessionStorage.setItem(
        storageKey,
        JSON.stringify({ operationId: review, quote }),
      );
    } catch {
      setError(
        'Não foi possível guardar a operação nesta aba. Verifique o armazenamento do navegador antes de confirmar.',
      );
      return;
    }
    setBusy(true);
    setError('');
    try {
      const result = await api.post<Receipt>(path, {
        operationId: review,
        quantity: quote.quantity,
        annualUnitPrice: quote.annualUnitPrice,
        activationDate: quote.activationDate,
        renewalDate: quote.renewalDate,
        expectedTotal: quote.total,
      });
      setReceipt(result);
      onConfirmed?.();
      setUncertain(false);
      sessionStorage.removeItem(storageKey);
    } catch (e) {
      if (
        e instanceof ApiError &&
        (e.status === 409 ||
          e.status === 422 ||
          (!uncertain && e.status === 403))
      ) {
        sessionStorage.removeItem(storageKey);
        setError(
          e.code === 'seat_quote_changed'
            ? 'A simulação mudou. Confira as novas datas e o valor antes de contratar novamente.'
            : errorMessage(e),
        );
        setReview(null);
        setQuote(null);
        setUncertain(false);
      } else {
        setError(
          'Não foi possível confirmar o resultado. Repita a mesma operação nesta aba.',
        );
        setUncertain(true);
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card className="max-w-3xl">
      <CardHeader>
        <CardTitle>{receipt ? 'Vagas ativadas' : 'Adicionar vagas'}</CardTitle>
      </CardHeader>
      <CardContent className="space-y-5">
        <p className="text-sm">
          Empresa pagadora <strong>{payer}</strong>
        </p>
        {!receipt && (
          <div className="flex flex-wrap items-end gap-3">
            <div className="space-y-2">
              <Label htmlFor="seat-quantity">Vagas adicionais</Label>
              <Input
                type="number"
                id="seat-quantity"
                min={1}
                step={1}
                value={quantity}
                disabled={busy || !!review}
                onChange={(event) => {
                  setQuantity(event.target.value);
                  setQuote(null);
                  setError('');
                }}
              />
            </div>
            {!quote && (
              <Button disabled={!valid || busy} onClick={simulate}>
                Simular valor
              </Button>
            )}
          </div>
        )}
        {quote && (
          <>
            <dl className="grid gap-4 rounded-lg bg-muted p-4 text-sm sm:grid-cols-2">
              <div>
                <dt>Preço anual por vaga</dt>
                <dd className="font-medium">
                  {formatMoney(quote.annualUnitPrice)}
                </dd>
              </div>
              <div>
                <dt>Ativação</dt>
                <dd className="font-medium">
                  {formatDate(quote.activationDate)}
                </dd>
              </div>
              <div>
                <dt>Dias cobrados</dt>
                <dd className="font-medium">
                  {quote.remainingDays} de {quote.cycleDays}
                </dd>
              </div>
              <div>
                <dt>Renovação mantida</dt>
                <dd className="font-medium">{formatDate(quote.renewalDate)}</dd>
              </div>
            </dl>
            <p className="text-sm text-muted-foreground">
              O cálculo inclui o dia da ativação e termina na véspera da
              renovação. As vagas são compartilhadas entre as empresas da
              assinatura. No próximo ciclo, as vagas adicionais exigem nova
              confirmação na empresa pagadora. Os acessos existentes continuam
              ativos. Sem saldo de vagas, novos usuários ficam bloqueados.
            </p>
            <div className="flex flex-wrap items-center justify-between gap-3 border-t pt-4">
              <span>
                Valor proporcional para {quote.quantity}{' '}
                {quote.quantity === 1 ? 'vaga' : 'vagas'}
              </span>
              <strong className="text-2xl tabular-nums">
                {formatMoney(quote.total)}
              </strong>
            </div>
          </>
        )}
        {error && <FormAlert message={error} />}
        {receipt ? (
          <p role="status" className="break-all text-sm">
            {receipt.invoiceId
              ? 'Fatura gerada · ' + receipt.invoiceId
              : 'Sem valor a faturar.'}
          </p>
        ) : (
          quote &&
          (review ? (
            <div className="space-y-3">
              <p className="text-sm">
                Ao confirmar, você ativa as vagas imediatamente e autoriza a
                cobrança do valor exibido.
              </p>
              <div className="flex flex-wrap gap-2">
                <Button disabled={busy} onClick={confirm}>
                  {uncertain ? 'Reenviar confirmação' : 'Confirmar contratação'}
                </Button>
                {!uncertain && (
                  <Button
                    variant="outline"
                    disabled={busy}
                    onClick={() => setReview(null)}
                  >
                    Voltar
                  </Button>
                )}
              </div>
            </div>
          ) : (
            <Button
              disabled={busy}
              onClick={() => setReview(crypto.randomUUID())}
            >
              Revisar contratação
            </Button>
          ))
        )}
      </CardContent>
    </Card>
  );
}
