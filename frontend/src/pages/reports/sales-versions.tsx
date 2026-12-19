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
const sharePath = '/reports/sales-item-totals/shares';
type Share = {
  id: string;
  reportId: string;
  revision: number;
  tenantWide: boolean;
};
type Received = Definition & {
  id: string;
  revision: number;
  tenantWide: boolean;
};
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
  const [receivedPage, setReceivedPage] = useState(1);
  const [confirm, setConfirm] = useState<{
    version: Saved;
    audience: 'company' | 'tenant';
    id: string;
  } | null>(null);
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
      api.get<{
        items: Saved[];
        hasMore: boolean;
        shares?: Share[];
        tenantPublisher?: boolean;
      }>(path, { page: String(page) }, { signal }),
    gcTime: 0,
    retry: false,
  });

  const received = useQuery({
    queryKey: [...prefix, 'shared', receivedPage],
    enabled: !!history.data?.shares,
    queryFn: ({ signal }) =>
      api.get<{ items: Received[]; hasMore: boolean }>(
        sharePath,
        { page: receivedPage },
        { signal },
      ),
    retry: false,
    gcTime: 0,
  });

  async function updateShare(revoke?: string) {
    setSaving(true);
    setError('');
    try {
      if (revoke) await api.delete(sharePath + '/' + revoke);
      else if (confirm) {
        const { version, id, audience } = confirm;
        await api.post(sharePath, {
          id,
          audience,
          reportId: version.reportId,
          revision: version.revision,
        });
      }
      setConfirm(null);
      toast.success(
        revoke ? 'Compartilhamento encerrado.' : 'Versão compartilhada.',
      );
    } catch (cause) {
      setError(errorMessage(cause));
    } finally {
      await client.invalidateQueries({ queryKey: prefix });
      setSaving(false);
    }
  }

  function open(version: Saved | Received) {
    setCurrent('reportId' in version ? version : null);
    setConfirm(null);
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
        Versões de relatório{' '}
        {current && ' · ' + current.name + ' · v' + current.revision}
      </summary>
      <p className="my-3 text-sm text-muted-foreground">
        Cada versão começa particular. São salvos os filtros, as datas exibidas
        e a ordem dos indicadores. Os valores são consultados ao abrir.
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
      {confirm && (
        <div className="my-3 rounded-lg border p-3 text-sm">
          <p>
            Compartilhar “{confirm.version.name}” v{confirm.version.revision}{' '}
            com{' '}
            {confirm.audience === 'tenant'
              ? 'todas as empresas do tenant'
              : 'esta empresa'}
            ?
          </p>
          <p>
            Os leitores verão o nome e os filtros. As vendas serão consultadas
            com as permissões de cada leitor.
          </p>
          <div className="mt-2 flex gap-2">
            <Button
              type="button"
              disabled={saving}
              onClick={() => updateShare()}
            >
              Confirmar compartilhamento
            </Button>
            <Button
              type="button"
              disabled={saving}
              variant="outline"
              onClick={() => setConfirm(null)}
            >
              Cancelar
            </Button>
          </div>
        </div>
      )}
      <h3 className="mt-4 font-semibold">Minhas versões</h3>
      {history.isError && <FormAlert message={errorMessage(history.error)} />}
      {history.isLoading && <p className="mt-3 text-sm">Carregando versões…</p>}
      {history.isSuccess && (
        <div className="mt-3 divide-y">
          {history.data.items.map((version) => {
            const share = history.data.shares?.find(
              (item) =>
                item.reportId === version.reportId &&
                item.revision === version.revision,
            );
            return (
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
                <div className="flex flex-wrap gap-2">
                  {history.data.shares &&
                    (share ? (
                      <Button
                        type="button"
                        variant="outline"
                        disabled={saving}
                        onClick={() => updateShare(share.id)}
                      >
                        Parar de compartilhar ·{' '}
                        {share.tenantWide ? 'Tenant' : 'Empresa'}
                      </Button>
                    ) : (
                      <>
                        <Button
                          type="button"
                          variant="outline"
                          disabled={saving}
                          onClick={() =>
                            setConfirm({
                              version,
                              audience: 'company',
                              id: crypto.randomUUID(),
                            })
                          }
                        >
                          Compartilhar na empresa
                        </Button>
                        {history.data.tenantPublisher && !version.storeId && (
                          <Button
                            type="button"
                            variant="outline"
                            disabled={saving}
                            onClick={() =>
                              setConfirm({
                                version,
                                audience: 'tenant',
                                id: crypto.randomUUID(),
                              })
                            }
                          >
                            Compartilhar no tenant
                          </Button>
                        )}
                      </>
                    ))}
                  <Button
                    type="button"
                    variant="outline"
                    disabled={saving}
                    onClick={() => open(version)}
                  >
                    Abrir
                  </Button>
                </div>
              </div>
            );
          })}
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
      {received.isError && <FormAlert message={errorMessage(received.error)} />}
      {received.isSuccess && (
        <div className="mt-4 space-y-2">
          <h3 className="font-semibold">Compartilhadas comigo</h3>
          {received.data.items.length === 0 && (
            <p className="text-sm text-muted-foreground">
              Sem versões nesta página.
            </p>
          )}
          {received.data.items.map((version) => (
            <div
              key={version.id}
              className="flex flex-wrap items-center justify-between gap-2 border-t py-2 text-sm"
            >
              <span>
                {version.name} · v{version.revision} ·{' '}
                {version.tenantWide ? 'Tenant' : 'Empresa'}
              </span>
              <Button
                type="button"
                variant="outline"
                disabled={saving}
                onClick={() => open(version)}
              >
                Usar como modelo
              </Button>
            </div>
          ))}
          {(receivedPage > 1 || received.data.hasMore) && (
            <div className="flex gap-2">
              <Button
                type="button"
                variant="outline"
                disabled={receivedPage === 1}
                onClick={() => setReceivedPage(receivedPage - 1)}
              >
                Anterior
              </Button>
              <Button
                type="button"
                variant="outline"
                disabled={!received.data.hasMore}
                onClick={() => setReceivedPage(receivedPage + 1)}
              >
                Próxima
              </Button>
            </div>
          )}
        </div>
      )}
    </details>
  );
}
