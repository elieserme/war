import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { operationId } from './fiscal-next';

const labels = {
  accepted: 'Aceito pelo SMTP',
  pending: 'Na fila',
  retry: 'Nova tentativa automática',
  failed: 'Tentativas esgotadas',
  suppressed: 'Suprimido',
  settings: 'Preferências alteradas',
  unknown: 'Sem dados da fila',
};
type Policy = {
  revision: number;
  enabled: boolean;
  recipients: string[];
  minimumPriority: string;
  categories: string[];
  startMinute: number;
  endMinute: number;
};
type Entry = {
  id: string;
  createdAt: string;
  actorId: string;
  status: keyof typeof labels;
  label: string;
  recipient: string;
  occurrences: number;
  attempts: number;
  acceptedAt?: string;
  nextAttempt?: string;
  retryOf?: string;
  reason?: string;
  canRetry: boolean;
  settings?: { before: Policy; after: Policy };
};
const date = (value: string) =>
  new Date(value).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo' });
function summary(p: Policy) {
  const time = (m: number) =>
    [Math.floor(m / 60), m % 60]
      .map((v) => String(v).padStart(2, '0'))
      .join(':');
  return [
    'Versão ' + p.revision,
    p.enabled ? 'Ativo' : 'Pausado',
    p.recipients.join(', '),
    p.minimumPriority === 'critical'
      ? 'Somente críticos'
      : 'Todas as prioridades',
    p.startMinute === p.endMinute
      ? 'Dia inteiro'
      : time(p.startMinute) + ' até ' + time(p.endMinute),
    p.categories.join(', '),
  ].join(' · ');
}
function Retry({
  entry,
  path,
  scope,
}: {
  entry: Entry;
  path: string;
  scope: string;
}) {
  const [id] = useState(operationId);
  const cache = useQueryClient();
  const send = useMutation({
    mutationFn: (reason: string) =>
      api.post(path + '/' + entry.id + '/retry', { id, reason }),
    onSuccess: () =>
      cache.invalidateQueries({
        queryKey: ['fiscal-next', scope, 'alert-history'],
      }),
  });
  if (send.isSuccess) return <p role="status">Reprocessamento solicitado.</p>;
  return (
    <details>
      <summary className="cursor-pointer font-medium">
        Reprocessar aviso
      </summary>
      <form
        className="grid gap-2 py-2"
        onSubmit={(e) => {
          e.preventDefault();
          const reason = String(
            new FormData(e.currentTarget).get('reason'),
          ).trim();
          if (reason.length >= 10 && !send.isPending) send.mutate(reason);
        }}
      >
        <p>
          O aviso original poderá chegar em duplicidade. Confira a causa da
          falha antes de iniciar o único ciclo adicional.
        </p>
        <label>
          Justificativa (10 a 500 caracteres)
          <input
            className="block w-full rounded border p-2"
            name="reason"
            required
            minLength={10}
            maxLength={500}
            pattern=".*\S.&#123;8,&#125;\S.*"
          />
        </label>
        <Button type="submit" disabled={send.isPending}>
          Confirmar reprocessamento
        </Button>
        {send.error && (
          <p role="alert">
            {send.error instanceof ApiError && send.error.status === 409
              ? 'Reprocessamento indisponível. Atualize o histórico e confira as preferências.'
              : errorMessage(send.error)}
          </p>
        )}
      </form>
    </details>
  );
}
export function AlertHistory({ base, scope }: { base: string; scope: string }) {
  const [filter, setFilter] = useState('');
  const [pages, setPages] = useState<string[]>([]);
  const before = pages.at(-1);
  const path = base + '/alert-history';
  const params = new URLSearchParams();
  if (filter) params.set('filter', filter);
  if (before) params.set('before', before);
  const query = useQuery({
    queryKey: ['fiscal-next', scope, 'alert-history', filter, before],
    queryFn: () =>
      api.get<{ items: Entry[]; next?: string }>(
        path + (params.size ? '?' + params : ''),
      ),
    refetchInterval: 60000,
  });
  const next = query.data?.next;
  return (
    <section className="space-y-3">
      <div className="flex flex-wrap items-center gap-3">
        <label>
          Situação{' '}
          <select
            className="rounded border p-2"
            value={filter}
            onChange={(e) => {
              setFilter(e.target.value);
              setPages([]);
            }}
          >
            <option value="">Todas</option>
            {Object.entries(labels).map(([key, value]) => (
              <option key={key} value={key}>
                {value}
              </option>
            ))}
          </select>
        </label>
        <Button
          variant="outline"
          disabled={query.isFetching}
          onClick={() => void query.refetch()}
        >
          Atualizar histórico
        </Button>
      </div>
      <p className="text-sm text-muted-foreground">
        Horário de Brasília. O aceite pelo SMTP não confirma a entrega na caixa
        de entrada.
      </p>
      {query.isPending && <p>Consultando histórico…</p>}
      {query.error && <p role="alert">{errorMessage(query.error)}</p>}
      {!query.error && query.data?.items.length === 0 && (
        <p>Nenhum registro encontrado.</p>
      )}
      {!query.error &&
        query.data?.items.map((e) => (
          <article
            className="space-y-2 rounded-xl border p-4 text-sm break-words"
            key={e.id}
          >
            <div className="flex flex-wrap justify-between gap-2">
              <strong>{labels[e.status]}</strong>
              <time dateTime={e.createdAt}>{date(e.createdAt)}</time>
            </div>
            {e.settings ? (
              <>
                <p>Antes · {summary(e.settings.before)}</p>
                <p>Depois · {summary(e.settings.after)}</p>
              </>
            ) : (
              <>
                <p>
                  {e.label} ({e.occurrences}) · {e.recipient} · Tentativas
                  realizadas {e.attempts}
                </p>
                {e.acceptedAt && <p>Aceite em {date(e.acceptedAt)}</p>}
                {e.nextAttempt && (
                  <p>Próxima tentativa a partir de {date(e.nextAttempt)}</p>
                )}
                {e.retryOf && (
                  <p>
                    Reprocessamento de {e.retryOf} · {e.reason}
                  </p>
                )}
              </>
            )}
            <p className="text-muted-foreground">
              Registro {e.id} · Responsável {e.actorId}
            </p>
            {e.canRetry && <Retry entry={e} path={path} scope={scope} />}
          </article>
        ))}
      <div className="flex gap-2">
        <Button
          variant="outline"
          disabled={!pages.length}
          onClick={() => setPages(pages.slice(0, -1))}
        >
          Anterior
        </Button>
        <Button
          variant="outline"
          disabled={!next}
          onClick={() => next && setPages([...pages, next])}
        >
          Próxima
        </Button>
      </div>
    </section>
  );
}
