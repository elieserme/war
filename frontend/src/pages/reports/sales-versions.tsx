import { useRef, useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { reportDateTime } from '@/api/report-calendar';
import { useAuth } from '@/auth/auth-context';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { FormAlert } from '@/components/erp/form-alert';

const path = '/reports/sales-item-totals/versions';
type Definition = {
  name: string;
  columns: string[];
  dateFrom: string;
  dateTo: string;
  groupBy: string;
  storeId: string | null;
};
type Saved = Definition & {
  reportId: string;
  revision: number;
  createdAt: string;
};

export function SalesVersions({
  query,
  valid,
  apply,
}: {
  query: Record<string, string>;
  valid: boolean;
  apply: (values: Record<string, string>, columns: string[]) => void;
}) {
  const { company, user } = useAuth();
  const client = useQueryClient();
  const [page, setPage] = useState(1);
  const [name, setName] = useState('');
  const [current, setCurrent] = useState<Saved | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');
  const pending = useRef<{
    signature: string;
    operationId: string;
    reportId: string;
  } | null>(null);
  const prefix = ['sales-versions', company?.id, user?.id];
  const history = useQuery({
    queryKey: [...prefix, page],
    queryFn: ({ signal }) =>
      api.get<{ items: Saved[]; hasMore: boolean }>(
        path,
        { page: String(page) },
        { signal },
      ),
    gcTime: 0,
    retry: false,
  });

  function open(version: Saved) {
    setCurrent(version);
    setName(version.name);
    setError('');
    apply(
      {
        dateFrom: version.dateFrom,
        dateTo: version.dateTo,
        groupBy: version.groupBy,
        storeId: version.storeId ?? '',
      },
      version.columns,
    );
  }

  async function save(copy: boolean) {
    const definition: Definition = {
      name: name.trim(),
      columns: query.columns.split(','),
      dateFrom: query.dateFrom,
      dateTo: query.dateTo,
      storeId: query.storeId || null,
      groupBy: query.groupBy ?? 'none',
    };
    const base = copy ? null : current;
    const expectedRevision = base?.revision ?? 0;
    const signature = JSON.stringify([
      definition,
      base?.reportId,
      expectedRevision,
    ]);
    setSaving(true);
    setError('');
    try {
      if (pending.current?.signature !== signature) {
        pending.current = {
          signature,
          operationId: crypto.randomUUID(),
          reportId: base?.reportId ?? crypto.randomUUID(),
        };
      }
      const { operationId, reportId } = pending.current;
      const saved = await api.post<Saved>(path, {
        ...definition,
        reportId,
        operationId,
        expectedRevision,
      });
      pending.current = null;
      setCurrent(saved);
      setPage(1);
      toast.success('Versão ' + saved.revision + ' salva.');
      await client.invalidateQueries({ queryKey: prefix });
    } catch (cause) {
      setError(
        cause instanceof ApiError && cause.code === 'report_revision_conflict'
          ? 'Já existe uma versão mais recente. Abra a última versão ou salve uma cópia.'
          : errorMessage(cause),
      );
      await client.invalidateQueries({ queryKey: prefix });
    } finally {
      setSaving(false);
    }
  }

  return (
    <details className="mb-5 rounded-xl border bg-card p-4">
      <summary className="cursor-pointer font-semibold">
        Minhas versões{' '}
        {current && ' · ' + current.name + ' · v' + current.revision}
      </summary>
      <p className="my-3 text-sm text-muted-foreground">
        Somente você nesta empresa. São salvos os filtros, as datas exibidas e a
        ordem dos indicadores. Os valores são consultados ao abrir.
      </p>
      <form
        className="flex flex-wrap gap-2"
        onSubmit={(event) => {
          event.preventDefault();
          if (valid && name.trim() && !saving) void save(false);
        }}
      >
        <Input
          className="max-w-sm"
          aria-label="Nome do relatório"
          placeholder="Nome do relatório"
          maxLength={100}
          value={name}
          disabled={saving}
          onChange={(event) => setName(event.target.value)}
        />
        <Button type="submit" disabled={saving || !valid || !name.trim()}>
          {current ? 'Salvar nova versão' : 'Salvar relatório'}
        </Button>
        {current && (
          <Button
            type="button"
            variant="outline"
            disabled={saving || !valid || !name.trim()}
            onClick={() => save(true)}
          >
            Salvar cópia
          </Button>
        )}
      </form>
      {error && <FormAlert message={error} />}
      {history.isError && <FormAlert message={errorMessage(history.error)} />}
      {history.isLoading && <p className="mt-3 text-sm">Carregando versões…</p>}
      {history.isSuccess && (
        <div className="mt-3 divide-y">
          {history.data.items.map((version) => (
            <div
              className="flex flex-wrap items-center justify-between gap-2 py-2"
              key={version.reportId + ':' + version.revision}
            >
              <div className="min-w-0 break-words text-sm">
                {version.name} · v{version.revision}{' '}
                <span className="text-muted-foreground">
                  {' '}
                  · {reportDateTime(version.createdAt)}
                </span>
              </div>
              <Button
                type="button"
                variant="outline"
                disabled={saving}
                onClick={() => open(version)}
              >
                Abrir
              </Button>
            </div>
          ))}
        </div>
      )}
      {(page > 1 || history.data?.hasMore) && (
        <div className="mt-3 flex gap-2">
          <Button
            type="button"
            variant="outline"
            disabled={page === 1}
            onClick={() => setPage(page - 1)}
          >
            Anterior
          </Button>
          <Button
            type="button"
            variant="outline"
            disabled={!history.data?.hasMore}
            onClick={() => setPage(page + 1)}
          >
            Próxima
          </Button>
        </div>
      )}
    </details>
  );
}
