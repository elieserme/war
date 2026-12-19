import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorMessage } from '@/api/client';
import { useProductNames, useWarehouses, warehouseLabel, type PendingLine } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { formatQuantity } from '@/shared/format';
import { operationId, prepareLine, type Operation } from './pending-stock';

const labels = { consume: 'Consumir reserva', receive: 'Receber', loss: 'Registrar extravio' };

export function PendingAction<T>({ line, operation, path, done }: {
  line: PendingLine; operation: Operation; path: string; done: (result: T) => void;
}) {
  const [text, setText] = useState('');
  const [notes, setNotes] = useState('');
  const [open, show] = useState(false);
  const [review, setReview] = useState<{ id: string; detail: NonNullable<ReturnType<typeof prepareLine>> }>();
  const detail = prepareLine(line, operation, text);
  const loss = operation === 'loss';
  const save = useMutation({
    mutationFn: (request: NonNullable<typeof review>) => api.post<T>(path + '/' + operation, {
      id: request.id, items: [request.detail.item], ...(loss ? { notes: notes.trim() } : {}),
    }),
    retry: false,
    onSuccess: result => {
      show(false);
      setReview(undefined);
      setText('');
      setNotes('');
      done(result);
    },
  });
  if (!open) return <Button type="button" variant="outline" onClick={() => show(true)}>{labels[operation]}</Button>;
  return (
    <div className="my-2 space-y-2 rounded border p-3 text-left">
      <strong>{labels[operation]}</strong>
      {review ? <>
        <p>Quantidade {formatQuantity(review.detail.item.quantity)} · Restante {formatQuantity(review.detail.after)}</p>
        {review.detail.lots.map(lot => <p key={lot.code}>{lot.code} · {formatQuantity(lot.quantity)}</p>)}
        {loss && <p>Justificativa · {notes}</p>}
        <Button type="button" disabled={save.isPending} onClick={() => save.mutate(review)}>
          {save.isPending ? 'Salvando…' : save.error ? 'Reenviar mesma operação' : 'Confirmar'}
        </Button>
      </> : <>
        <label>Quantidade<Input inputMode="decimal" value={text} onChange={e => setText(e.target.value)} /></label>
        {text && !detail && <p role="alert">Informe uma quantidade positiva até o saldo pendente, com até quatro casas decimais.</p>}
        {loss && <label>Justificativa (mínimo de 5 caracteres)
          <Input value={notes} maxLength={500} onChange={e => setNotes(e.target.value)} /></label>}
        <Button type="button" disabled={!detail || (loss && notes.trim().length < 5)}
          onClick={() => detail && setReview({ id: operationId(), detail })}>Revisar</Button>
      </>}
      <Button type="button" variant="ghost" disabled={save.isPending}
        onClick={() => { show(false); setReview(undefined); save.reset(); }}>Cancelar</Button>
      {save.error && <p role="alert">{save.error instanceof ApiError && save.error.status === 409
        ? 'Conflito de estoque. Atualize a página e confira o saldo antes de continuar.'
        : errorMessage(save.error) + ' Confira o histórico antes de iniciar outra operação.'}</p>}
    </div>
  );
}

type Reservation = { id: string; code: string; warehouseId: string; items: PendingLine[] };

function ReservationList({ company }: { company: string }) {
  const [page, go] = useState(0);
  const cache = useQueryClient();
  const warehouses = useWarehouses();
  const [message, notify] = useState('');
  const result = useQuery({
    queryKey: ['stock/reservations', company, page],
    queryFn: () => api.get<Reservation[]>('/stock/reservations', { status: 'active', page, size: 20 }),
  });
  const names = useProductNames(result.data?.flatMap(doc => doc.items.map(line => line.productId)) ?? []);
  return (
    <div className="space-y-3 py-3">
      {message && <p role="status">{message}</p>}
      {result.isLoading && <p>Consultando reservas…</p>}
      {result.error && <p role="alert">{errorMessage(result.error)}</p>}
      {result.data?.length === 0 && <p>Sem reservas nesta página.</p>}
      {result.data?.map(doc => <section className="rounded border p-3" key={doc.id}>
        <strong>{doc.code} · {warehouseLabel(warehouses.data, doc.warehouseId)}</strong>
        {doc.items.filter(line => Number(line.remaining) > 0).map(line => (
          <div className="flex flex-wrap items-center justify-between gap-3 py-2" key={line.id ?? line.productId}>
            <span>{names.get(line.productId)?.name ?? line.productId} · Pendente {formatQuantity(line.remaining!)}</span>
            <PendingAction<Reservation> line={line} operation="consume" path={'/stock/reservations/' + doc.id}
              done={() => {
                notify('Consumo registrado em ' + doc.code + '.');
                void cache.invalidateQueries({ predicate: q => String(q.queryKey[0]).startsWith('stock') });
              }} />
          </div>
        ))}
      </section>)}
      <Button variant="outline" disabled={!page} onClick={() => go(page - 1)}>Anterior</Button>
      <Button variant="outline" disabled={result.data?.length !== 20} onClick={() => go(page + 1)}>Próxima</Button>
    </div>
  );
}

export function ReservationPanel() {
  const { company, can } = useAuth();
  const [open, show] = useState(false);
  if (!company || !can('stock.adjust')) return null;
  return (
    <section className="mb-4">
      <Button type="button" variant="outline" aria-expanded={open} onClick={() => show(!open)}>Reservas ativas</Button>
      {open && <ReservationList key={company.id} company={company.id} />}
    </section>
  );
}
