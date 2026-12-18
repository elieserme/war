import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useMutation } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { operationId, type Slot } from './fiscal-next';

function describe(error: unknown) {
  if (error instanceof ApiError) {
    if (error.code === 'cancellation_window_unavailable')
      return 'A janela de cancelamento não está disponível. Confira o horário da autorização.';
    if (error.code === 'cancellation_unavailable')
      return 'Cancelamento indisponível. Atualize a situação do documento.';
    if (error.code === 'source_changed')
      return 'Confira o estado da venda e as devoluções antes de cancelar.';
  }
  return errorMessage(error);
}
export type Command = {
  url: string;
  label: string;
  slot?: Slot;
  cancel?: boolean;
};
export function Confirmation({
  command,
  close,
}: {
  command: Command;
  close: (done: boolean) => void;
}) {
  const [id, setId] = useState(operationId);
  const [reason, setReason] = useState('');
  const { slot, cancel, url, label } = command;
  const send = useMutation({
    retry: false,
    mutationFn: () =>
      api.post(url, {
        id,
        reason: reason.trim(),
        ...(cancel ? { goodsNotDispatched: true } : {}),
        ...(slot
          ? {
              year: slot.year,
              first: slot.number,
              last: slot.number,
              reservations: [slot.documentId],
            }
          : {}),
      }),
    onSuccess: () => close(true),
  });
  return (
    <form
      className="space-y-3 rounded-xl border p-4"
      onSubmit={(e) => {
        e.preventDefault();
        if (!send.isPending && reason.trim().length >= 15) send.mutate();
      }}
    >
      <h2 className="font-bold break-all">{label}</h2>
      <fieldset disabled={send.isPending} className="space-y-3">
        {cancel && (
          <label>
            <input type="checkbox" required /> Confirmo que a mercadoria não
            saiu. O estorno da venda é separado.
          </label>
        )}
        {cancel && (
          <p>
            O ambiente de homologação verifica o prazo de 30 minutos desde a
            autorização.
          </p>
        )}
        <textarea
          className="block w-full rounded border p-2"
          required
          aria-label="Justificativa"
          placeholder="Justificativa de 15 a 255 caracteres"
          maxLength={255}
          value={reason}
          onChange={(e) => {
            setReason(
              cancel ? e.target.value.replace(/\s+/g, ' ') : e.target.value,
            );
            if (send.isError) {
              send.reset();
              setId(operationId());
            }
          }}
        />
        {send.error && <p role="alert">{describe(send.error)}</p>}
        <Button type="submit" disabled={reason.trim().length < 15}>
          Confirmar em homologação
        </Button>{' '}
        <Button variant="outline" type="button" onClick={() => close(false)}>
          Voltar
        </Button>
      </fieldset>
    </form>
  );
}
