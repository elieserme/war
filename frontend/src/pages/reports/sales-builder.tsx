import { useState, type ComponentType } from 'react';
import { api, errorMessage } from '@/api/client';
import { reportPeriods, resolvePeriod } from '@/api/report-calendar';
import {
  emitFile,
  filtersOf,
  formatCell,
  reportQuery,
  type ReportEntry,
  type ReportParam,
} from '@/api/reports';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Label } from '@/components/ui/label';
import { FormAlert } from '@/components/erp/form-alert';
import { SalesVersions } from './sales-versions';

type Values = Record<string, string>;
type Metrics = Record<string, string | number | null>;
type PeriodSummary = {
  totals: Metrics;
  groups: { period: string; values: Metrics }[];
};
type FilterProps = {
  report: string;
  param: ReportParam;
  value: string;
  values: Values;
  onChange: (value: string) => void;
};
type Format = 'pdf' | 'csv' | 'xlsx';

export function moveMetric(keys: string[], index: number, step: number) {
  const next = [...keys];
  const target = index + step;
  if (target >= 0 && target < keys.length)
    [next[index], next[target]] = [next[target], next[index]];
  return next;
}

export function salesSelection(
  values: Values,
  keys: string[],
  columns: ReportEntry['columns'],
) {
  const selected = keys.flatMap((key) =>
    columns.filter((column) => column.key === key),
  );
  const valid =
    !!values.dateFrom &&
    !!values.dateTo &&
    values.dateFrom <= values.dateTo &&
    selected.length > 0;
  return {
    selected,
    valid,
    query: reportQuery({
      ...values,
      columns: selected.map((column) => column.key).join(','),
    }),
  };
}

export function SalesBuilder({
  report,
  Filter,
}: {
  report: ReportEntry;
  Filter: ComponentType<FilterProps>;
}) {
  const { company, user } = useAuth();
  const [values, setValues] = useState(() =>
    filtersOf(report.params, new URLSearchParams()),
  );
  const [keys, setKeys] = useState(() =>
    report.columns.map((column) => column.key),
  );
  const [busy, setBusy] = useState<Format | null>(null);
  const { selected, valid, query } = salesSelection(
    values,
    keys,
    report.columns,
  );
  const result = useQuery({
    queryKey: ['reports', company?.id, user?.id, report.id, query],
    queryFn: async ({ signal }): Promise<PeriodSummary> => {
      const path = '/reports/' + report.id;
      const params = { ...query, format: 'json' };
      if (query.groupBy === 'day' || query.groupBy === 'month')
        return api.get<PeriodSummary>(path, params, { signal });
      return {
        totals: await api.get<Metrics>(path, params, { signal }),
        groups: [],
      };
    },
    enabled: valid,
    gcTime: 0,
    retry: false,
  });
  async function download(format: Format) {
    setBusy(format);
    try {
      await emitFile(report.id, query, format);
    } catch (error) {
      toast.error(errorMessage(error));
    } finally {
      setBusy(null);
    }
  }

  return (
    <div>
      <PageToolbar title={report.title} description={report.description} />
      {report.privateVersions && (
        <SalesVersions
          query={query}
          valid={valid}
          apply={(filters, columns) => {
            setValues(filters);
            setKeys(columns);
          }}
        />
      )}
      <div className="grid gap-5 lg:grid-cols-[20rem_minmax(0,1fr)]">
        <Card>
          <CardContent className="space-y-5 pt-5">
            <div className="space-y-3">
              <h2 className="font-semibold">Período e loja</h2>
              <div
                className="flex flex-wrap gap-2"
                role="group"
                aria-label="Atalhos de período"
              >
                {(
                  Object.keys(reportPeriods) as (keyof typeof reportPeriods)[]
                ).map((period) => (
                  <Button
                    key={period}
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() => {
                      const dates = resolvePeriod(period);
                      setValues((current) => ({ ...current, ...dates }));
                    }}
                  >
                    {reportPeriods[period]}
                  </Button>
                ))}
              </div>
              <p className="text-xs text-muted-foreground">
                Datas no horário de São Paulo.
              </p>
            </div>
            {report.params.map((param) => (
              <div className="space-y-2" key={param.name}>
                <Label htmlFor={'param-' + param.name}>{param.label}</Label>
                <Filter
                  report={report.id}
                  param={param}
                  values={values}
                  value={values[param.name] ?? ''}
                  onChange={(value) =>
                    setValues((current) => ({
                      ...current,
                      [param.name]: value,
                    }))
                  }
                />
              </div>
            ))}
            <fieldset className="space-y-3 border-t pt-4">
              <legend className="font-semibold">Indicadores</legend>
              {report.columns.map((column) => (
                <label
                  key={column.key}
                  className="flex items-center gap-2 text-sm"
                >
                  <input
                    type="checkbox"
                    checked={keys.includes(column.key)}
                    onChange={(event) =>
                      setKeys(
                        event.target.checked
                          ? [...keys, column.key]
                          : keys.filter((key) => key !== column.key),
                      )
                    }
                  />
                  {column.label}
                </label>
              ))}
            </fieldset>
          </CardContent>
        </Card>
        <Card className="self-start">
          <CardContent className="space-y-5 pt-5">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <h2 className="font-semibold">Prévia</h2>
              <div className="flex gap-2">
                {(['csv', 'xlsx', 'pdf'] as const).map((format) => (
                  <Button
                    key={format}
                    variant="outline"
                    disabled={
                      !valid || !result.isSuccess || result.isFetching || !!busy
                    }
                    onClick={() => download(format)}
                  >
                    {busy === format
                      ? 'Gerando…'
                      : format === 'xlsx'
                        ? 'Excel'
                        : format.toUpperCase()}
                  </Button>
                ))}
              </div>
            </div>
            {!valid ? (
              <FormAlert
                message={
                  selected.length
                    ? 'Informe um período válido.'
                    : 'Selecione pelo menos um indicador.'
                }
              />
            ) : result.isError ? (
              <FormAlert message={errorMessage(result.error)} />
            ) : (
              <div
                aria-busy={result.isFetching}
                aria-live="polite"
                className="divide-y"
              >
                {selected.map((column, index) => (
                  <div
                    key={column.key}
                    className="flex flex-wrap items-center gap-3 py-4"
                  >
                    <span className="grow text-sm text-muted-foreground">
                      {column.label}
                    </span>
                    <strong className="text-lg tabular-nums">
                      {result.data
                        ? formatCell(
                            column.type,
                            result.data.totals[column.key],
                          )
                        : '…'}
                    </strong>
                    <div className="flex">
                      {[-1, 1].map((step) => (
                        <Button
                          key={step}
                          variant="ghost"
                          aria-label={
                            (step < 0 ? 'Subir ' : 'Descer ') + column.label
                          }
                          disabled={
                            index + step < 0 || index + step >= selected.length
                          }
                          onClick={() => setKeys(moveMetric(keys, index, step))}
                        >
                          {step < 0 ? '↑' : '↓'}
                        </Button>
                      ))}
                    </div>
                  </div>
                ))}
              </div>
            )}
            {valid &&
              result.isSuccess &&
              (query.groupBy === 'day' || query.groupBy === 'month') && (
                <div className="overflow-x-auto">
                  <table className="w-full whitespace-nowrap text-right text-sm tabular-nums">
                    <caption className="pb-3 text-left font-semibold">
                      Vendas por {query.groupBy === 'day' ? 'dia' : 'mês'}
                    </caption>
                    <thead className="bg-muted">
                      <tr>
                        <th scope="col" className="p-3 text-left">
                          Período
                        </th>
                        {selected.map((column) => (
                          <th key={column.key} scope="col" className="p-3">
                            {column.label}
                          </th>
                        ))}
                      </tr>
                    </thead>
                    <tbody>
                      {result.data.groups.map((group) => (
                        <tr key={group.period} className="border-b">
                          <th scope="row" className="p-3 text-left font-normal">
                            {group.period.split('-').reverse().join('/')}
                          </th>
                          {selected.map((column) => (
                            <td key={column.key} className="p-3">
                              {formatCell(
                                column.type,
                                group.values[column.key],
                              )}
                            </td>
                          ))}
                        </tr>
                      ))}
                      {!result.data.groups.length && (
                        <tr>
                          <td
                            colSpan={selected.length + 1}
                            className="p-5 text-center"
                          >
                            Nenhuma venda no período.
                          </td>
                        </tr>
                      )}
                    </tbody>
                    <tfoot className="bg-muted font-semibold">
                      <tr>
                        <th scope="row" className="p-3 text-left">
                          Total
                        </th>
                        {selected.map((column) => (
                          <td key={column.key} className="p-3">
                            {formatCell(
                              column.type,
                              result.data.totals[column.key],
                            )}
                          </td>
                        ))}
                      </tr>
                    </tfoot>
                  </table>
                </div>
              )}
            <p className="text-xs text-muted-foreground">
              Itens após descontos e devoluções, sem frete nem acréscimos. A
              exportação consulta os dados novamente.
            </p>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
