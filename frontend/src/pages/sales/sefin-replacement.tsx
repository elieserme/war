import { useRef, type FormEvent } from 'react';
import { api } from '@/api/client';
import { useMutation } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { operationId } from '../fiscal/fiscal-next';
import { explain } from '../settings/tax-panel';

type Change = {
  originalKey: string;
  series: number;
  number: number;
  description: string;
  reason: string;
};
export function Replacement({
  path,
  originalKey,
  close,
  refresh,
}: {
  path: string;
  originalKey: string;
  close: () => void;
  refresh: () => Promise<void>;
}) {
  const identity = useRef({ body: '', id: '' });
  const request = useMutation({
    retry: false,
    mutationFn: (change: Change) => {
      const body = JSON.stringify(change);
      if (identity.current.body !== body)
        identity.current = { body, id: operationId() };
      return api.post(path + '/replacement', {
        ...change,
        id: identity.current.id,
      });
    },
    onSuccess: refresh,
  });
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const fields = new FormData(e.currentTarget);
    const description = String(fields.get('description') ?? '').trim();
    const reason = String(fields.get('reason') ?? '').trim();
    if (
      request.isPending ||
      !fields.has('confirm') ||
      !description ||
      reason.length < 15
    )
      return;
    request.mutate({
      originalKey,
      description,
      reason,
      series: Number(fields.get('series')),
      number: Number(fields.get('number')),
    });
  }
  const style = 'block w-full rounded-md border p-2';
  return (
    <form onSubmit={submit}>
      <fieldset disabled={request.isPending} className="space-y-2">
        <legend>Substituir NFS-e de teste</legend>
        <p>
          Corrija apenas a descrição. A nova DPS manterá os valores, o tomador e
          os tributos. Esta versão permite uma substituição por documento.
        </p>
        <label>
          Série da nova DPS
          <input
            className={style}
            name="series"
            required
            type="number"
            min="1"
            max="89999"
          />
        </label>
        <label>
          Número da nova DPS
          <input
            className={style}
            name="number"
            required
            type="number"
            min="1"
            max="999999999999999"
          />
        </label>
        <label>
          Descrição corrigida
          <input
            className={style}
            name="description"
            required
            maxLength={2000}
            pattern=".*\S.*"
          />
        </label>
        <label>
          Justificativa da substituição
          <input
            className={style}
            name="reason"
            required
            minLength={15}
            maxLength={255}
            onChange={(e) =>
              e.target.setCustomValidity(
                e.target.value.trim().length < 15
                  ? 'Informe pelo menos 15 caracteres.'
                  : '',
              )
            }
          />
        </label>
        <label className="block">
          <input type="checkbox" required name="confirm" /> Confirmo a
          substituição em produção restrita. A venda continuará bloqueada para
          estorno.
        </label>
        <Button type="submit">Assinar e enviar substituição</Button>
        <Button type="button" variant="outline" onClick={close}>
          Voltar
        </Button>
        {request.error && <p role="alert">{explain(request.error)}</p>}
      </fieldset>
    </form>
  );
}
