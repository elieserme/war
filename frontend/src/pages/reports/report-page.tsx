/**
 * A report (/reports/:id): the filters made from the parameters of the catalog (in the URL),
 * the preview in a table (format=json) and the PDF (made by the API) and CSV of the same filters.
 */
import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { FileDown, FileSpreadsheet, LoaderCircle, Play, Printer } from '@/components/icons';
import { useParams, useSearchParams } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { useAccounts } from '@/api/finance';
import { flattenTree, useCategoryTree } from '@/api/registers';
import { BrandPicker } from '@/components/erp/pickers';
import {
  emitFile,
  filtersOf,
  filtersToUrl,
  formatCell,
  missingRequired,
  numericColumn,
  type ReportEntry,
  type ReportParam,
  reportQuery,
  type ReportResult,
  useReportCatalog,
  valueLabel,
  withGroups,
} from '@/api/reports';
import { type InventoryCount, useProductNames, usePartnerNames, useWarehouses, warehouseLabel } from '@/api/stock';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { useStore } from '@/providers/store-provider';
import { reportDateTime as formatDateTime } from '@/api/report-calendar';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Switch } from '@/components/ui/switch';
import { Table, TableBody, TableCell, TableFooter, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { useUserNames } from '@/components/erp/audit-timeline';
import { FormAlert } from '@/components/erp/form-alert';
import { CustomerPicker, ProductSearch } from '@/components/erp/pickers';
import { NotFoundPage } from '@/pages/errors/error-pages';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { SalesBuilder } from './sales-builder';

const ALL = '__all__';

/** The filters said in the feminine ("Todas"). */
const FEMININE = new Set(['storeId', 'categoryId', 'brandId', 'accountId', 'status']);

type Choice = { value: string; label: string };

/** A select of options; blank = every one (or "Escolha" when required). */
function ChoiceInput({ param, value, onChange, options }: { param: ReportParam; value: string; onChange: (value: string) => void; options: Choice[] }) {
  return (
    <Select value={value || (param.required ? '' : ALL)} onValueChange={(next) => onChange(next === ALL ? '' : next)}>
      <SelectTrigger aria-label={param.label}>
        <SelectValue placeholder="Escolha" />
      </SelectTrigger>
      <SelectContent>
        {!param.required && <SelectItem value={ALL}>{FEMININE.has(param.name) ? 'Todas' : 'Todos'}</SelectItem>}
        {options.map((option) => (
          <SelectItem key={option.value} value={option.value}>
            {option.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

function ProductInput({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const names = useProductNames(value ? [value] : []);
  const name = value ? names.get(value) : undefined;
  if (value) {
    return (
      <div className="flex h-8.5 items-center justify-between gap-2 rounded-md border border-input px-3 text-sm">
        <span className="truncate">{name ? `${name.sku} · ${name.name}` : '…'}</span>
        <Button variant="link" size="sm" onClick={() => onChange('')}>
          Trocar
        </Button>
      </div>
    );
  }
  return <ProductSearch onPick={(product) => onChange(product.id)} placeholder="Todos (busque um produto)" />;
}

function PartnerInput({ value, onChange, role }: { value: string; onChange: (value: string) => void; role: 'customer' | 'supplier' }) {
  const names = usePartnerNames([value || null]);
  const choice = value ? { id: value, name: names.get(value) ?? '…', document: null } : null;
  return <CustomerPicker role={role} value={choice} onChange={(next) => onChange(next?.id ?? '')} />;
}

function useCounts(enabled: boolean) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['inventory-counts', company?.id, 'report-options'],
    queryFn: ({ signal }) => api.get<InventoryCount[]>('/inventory-counts', { size: 50, sort: '-createdAt' }, { signal }),
    enabled,
  });
}

function useSessions(enabled: boolean) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['cash-sessions', company?.id, 'report-options'],
    queryFn: ({ signal }) => api.get<{ id: string; storeId: string; openedAt: string; status: string }[]>('/cash-sessions', { size: 50 }, { signal }),
    enabled,
  });
}

function CategoryParam({ param, value, onChange }: { param: ReportParam; value: string; onChange: (value: string) => void }) {
  const categories = useCategoryTree();
  return <ChoiceInput param={param} value={value} onChange={onChange} options={flattenTree(categories.data ?? []).map((each) => ({ value: each.id, label: each.path }))} />;
}

function WarehouseParam({ param, value, onChange }: { param: ReportParam; value: string; onChange: (value: string) => void }) {
  const warehouses = useWarehouses();
  return <ChoiceInput param={param} value={value} onChange={onChange} options={(warehouses.data ?? []).map((each) => ({ value: each.id, label: warehouseLabel(warehouses.data, each.id) }))} />;
}

function AccountParam({ param, value, onChange }: { param: ReportParam; value: string; onChange: (value: string) => void }) {
  const accounts = useAccounts();
  return <ChoiceInput param={param} value={value} onChange={onChange} options={(accounts.data ?? []).map((each) => ({ value: each.id, label: each.name }))} />;
}

function UserParam({ param, value, onChange }: { param: ReportParam; value: string; onChange: (value: string) => void }) {
  const users = useUserNames();
  return <ChoiceInput param={param} value={value} onChange={onChange} options={[...users.entries()].map(([id, name]) => ({ value: id, label: name }))} />;
}

function CountParam({ param, value, onChange }: { param: ReportParam; value: string; onChange: (value: string) => void }) {
  const warehouses = useWarehouses();
  const counts = useCounts(true);
  return <ChoiceInput param={param} value={value} onChange={onChange} options={(counts.data ?? []).map((each) => ({ value: each.id, label: `${each.code} · ${warehouseLabel(warehouses.data, each.warehouseId)}` }))} />;
}

function SessionParam({ param, value, onChange }: { param: ReportParam; value: string; onChange: (value: string) => void }) {
  const { stores } = useStore();
  const sessions = useSessions(true);
  return (
    <ChoiceInput
      param={param}
      value={value}
      onChange={onChange}
      options={(sessions.data ?? []).map((each) => ({
        value: each.id,
        label: `${formatDateTime(each.openedAt)} · ${stores.find((store) => store.id === each.storeId)?.name ?? ''}${each.status === 'open' ? ' (aberto)' : ''}`,
      }))}
    />
  );
}

/** The input of a filter: by its type, and for the ids, by the name (the register it points at). */
function ParamInput({ report, param, value, values, onChange }: { report: string; param: ReportParam; value: string; values: Record<string, string>; onChange: (value: string) => void }) {
  const { stores } = useStore();

  switch (param.type) {
    case 'date':
      return <Input id={`param-${param.name}`} type="date" value={value} onChange={(event) => onChange(event.target.value)} />;
    case 'month':
      return <Input id={`param-${param.name}`} type="month" value={value} onChange={(event) => onChange(event.target.value)} />;
    case 'decimal':
      return <Input id={`param-${param.name}`} inputMode="decimal" value={value} onChange={(event) => onChange(event.target.value.replace(',', '.'))} />;
    case 'boolean':
      return (
        <div className="flex h-8.5 items-center">
          <Switch id={`param-${param.name}`} checked={value === 'true'} onCheckedChange={(checked) => onChange(checked ? 'true' : 'false')} />
        </div>
      );
    case 'enum':
      return <ChoiceInput param={param} value={value} onChange={onChange} options={(param.values ?? []).map((each) => ({ value: each, label: valueLabel(report, param.name, each) }))} />;
    case 'uuid':
      break;
    default:
      return <Input id={`param-${param.name}`} value={value} onChange={(event) => onChange(event.target.value)} />;
  }

  switch (param.name) {
    case 'categoryId':
      return <CategoryParam param={param} value={value} onChange={onChange} />;
    case 'brandId':
      return <BrandPicker id={`param-${param.name}`} value={value || null} onChange={(id) => onChange(id ?? '')} empty={param.required ? 'Escolha a marca' : 'Todas'} />;
    case 'storeId':
      return <ChoiceInput param={param} value={value} onChange={onChange} options={stores.map((each) => ({ value: each.id, label: each.name }))} />;
    case 'warehouseId':
      return <WarehouseParam param={param} value={value} onChange={onChange} />;
    case 'accountId':
      return <AccountParam param={param} value={value} onChange={onChange} />;
    case 'sellerId':
    case 'userId':
    case 'technicianId':
      return <UserParam param={param} value={value} onChange={onChange} />;
    case 'countId':
      return <CountParam param={param} value={value} onChange={onChange} />;
    case 'sessionId':
      return <SessionParam param={param} value={value} onChange={onChange} />;
    case 'productId':
      return <ProductInput value={value} onChange={onChange} />;
    case 'customerId':
    case 'partnerId':
      return <PartnerInput value={value} onChange={onChange} role={values.kind === 'payable' ? 'supplier' : 'customer'} />;
    default:
      return <Input id={`param-${param.name}`} value={value} onChange={(event) => onChange(event.target.value)} />;
  }
}

const REPORT_PAGE_SIZE = 200;

function ResultTable({ result }: { result: ReportResult }) {
  const lines = useMemo(() => withGroups(result.rows), [result.rows]);
  const [page, setPage] = useState(0);
  useEffect(() => setPage(0), [result]);
  const pageCount = Math.max(1, Math.ceil(lines.length / REPORT_PAGE_SIZE));
  const safePage = Math.min(page, pageCount - 1);
  const visible = useMemo(
    () => (lines.length > REPORT_PAGE_SIZE ? lines.slice(safePage * REPORT_PAGE_SIZE, (safePage + 1) * REPORT_PAGE_SIZE) : lines),
    [lines, safePage],
  );
  const totals = result.totals && Object.keys(result.totals).length ? result.totals : null;
  return (
    <div>
      <Table>
        <TableHeader>
          <TableRow>
            {result.columns.map((column) => (
              <TableHead key={column.key} className={cn('whitespace-nowrap', numericColumn(column.type) && 'text-end')}>
                {column.label}
              </TableHead>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {visible.map((line, offset) => {
            const index = safePage * REPORT_PAGE_SIZE + offset;
            return line.kind === 'group' ? (
              <TableRow key={`g${index}`} className="bg-muted/40 hover:bg-muted/40">
                <TableCell colSpan={result.columns.length} className="font-semibold text-foreground">
                  {line.title}
                </TableCell>
              </TableRow>
            ) : (
              <TableRow key={index}>
                {result.columns.map((column) => {
                  const value = line.row[column.key];
                  return (
                    <TableCell
                      key={column.key}
                      className={cn(
                        numericColumn(column.type) && 'text-end tabular-nums whitespace-nowrap',
                        column.type === 'money' && Number(value) < 0 && 'text-red-600',
                        // The DRE indents its lines with spaces
                        'whitespace-pre-wrap',
                      )}
                    >
                      {formatCell(column.type, value)}
                    </TableCell>
                  );
                })}
              </TableRow>
            );
          })}
          {!result.rows.length && (
            <TableRow>
              <TableCell colSpan={result.columns.length} className="py-10 text-center text-muted-foreground">
                Nada encontrado com estes filtros.
              </TableCell>
            </TableRow>
          )}
        </TableBody>
        {totals && result.rows.length > 0 && (
          <TableFooter>
            <TableRow>
              {result.columns.map((column, index) => (
                <TableCell key={column.key} className={cn('font-semibold', numericColumn(column.type) && 'text-end tabular-nums whitespace-nowrap')}>
                  {column.key in totals ? formatCell(column.type, totals[column.key]) : index === 0 ? 'Total' : ''}
                </TableCell>
              ))}
            </TableRow>
          </TableFooter>
        )}
      </Table>
      {pageCount > 1 && (
        <div className="flex items-center justify-between border-t border-border px-4 py-3 text-sm text-muted-foreground">
          <span>
            Página {safePage + 1} de {pageCount} ({lines.length} linhas)
          </span>
          <div className="flex gap-2">
            <Button variant="outline" size="sm" disabled={safePage === 0} onClick={() => setPage((p) => Math.max(0, p - 1))}>
              Anterior
            </Button>
            <Button variant="outline" size="sm" disabled={safePage >= pageCount - 1} onClick={() => setPage((p) => Math.min(pageCount - 1, p + 1))}>
              Próxima
            </Button>
          </div>
        </div>
      )}
    </div>
  );
}

function Report({ report }: { report: ReportEntry }) {
  const { company } = useAuth();
  const [url, setUrl] = useSearchParams();
  const applied = useMemo(() => filtersOf(report.params, url), [report.params, url]);
  const [values, setValues] = useState(applied);
  const [busy, setBusy] = useState<'pdf' | 'csv' | null>(null);
  useEffect(() => setValues(applied), [applied]);

  const missing = missingRequired(report.params, applied);
  const result = useQuery({
    queryKey: ['reports', company?.id, report.id, reportQuery(applied)],
    queryFn: ({ signal }) => api.get<ReportResult>(`/reports/${report.id}`, { ...reportQuery(applied), format: 'json' }, { signal }),
    enabled: !missing.length,
  });

  const changed = JSON.stringify(values) !== JSON.stringify(applied);
  const apply = () => setUrl(filtersToUrl(report.params, values), { replace: true });
  const file = async (format: 'pdf' | 'csv') => {
    setBusy(format);
    try {
      await emitFile(report.id, values, format, format === 'pdf');
    } catch (error) {
      toast.error(errorMessage(error));
    } finally {
      setBusy(null);
    }
  };
  const blank = missingRequired(report.params, values);

  return (
    <div>
      <PageToolbar
        title={report.title}
        description={report.description}
        actions={
          <>
            {report.formats.includes('csv') && (
              <Button variant="outline" disabled={!!blank.length || !!busy} onClick={() => file('csv')}>
                {busy === 'csv' ? <LoaderCircle className="animate-spin" /> : <FileSpreadsheet />} Exportar CSV
              </Button>
            )}
            {report.formats.includes('pdf') && (
              <Button variant="outline" disabled={!!blank.length || !!busy} onClick={() => file('pdf')}>
                {busy === 'pdf' ? <LoaderCircle className="animate-spin" /> : <FileDown />} Baixar PDF
              </Button>
            )}
          </>
        }
      />
      {report.params.length > 0 && (
        <Card className="mb-5">
          <CardContent className="pt-5">
            <form
              className="grid items-end gap-4 sm:grid-cols-2 lg:grid-cols-4"
              onSubmit={(event) => {
                event.preventDefault();
                apply();
              }}
            >
              {report.params.map((param) => (
                <div key={param.name} className={cn('space-y-2', ['productId', 'customerId', 'partnerId'].includes(param.name) && 'sm:col-span-2')}>
                  <Label htmlFor={`param-${param.name}`}>
                    {param.label}
                    {param.required && <span className="text-destructive"> *</span>}
                  </Label>
                  <ParamInput report={report.id} param={param} value={values[param.name] ?? ''} values={values} onChange={(value) => setValues((current) => ({ ...current, [param.name]: value }))} />
                </div>
              ))}
              <div className="flex items-end lg:col-start-4 lg:justify-end">
                <Button type="submit" disabled={!!blank.length} variant={changed ? 'default' : 'outline'}>
                  <Play /> Gerar
                </Button>
              </div>
            </form>
          </CardContent>
        </Card>
      )}
      {missing.length > 0 && <FormAlert variant="info" message={`Preencha ${missing.join(', ')} e clique em Gerar.`} />}
      {result.isError && <FormAlert message={errorMessage(result.error)} />}
      {result.isLoading && <Skeleton className="h-72" />}
      {result.data && (
        <Card>
          <CardHeader className="flex-wrap gap-2 py-4">
            <CardTitle>{result.data.title}</CardTitle>
            <div className="flex flex-wrap items-center gap-1.5">
              {result.data.filters.map((filter) => (
                <Badge key={filter} variant="secondary">
                  {filter}
                </Badge>
              ))}
              {result.isFetching && <LoaderCircle className="size-4 animate-spin text-muted-foreground" />}
            </div>
          </CardHeader>
          <CardContent className="p-0" data-testid="report-result">
            <ResultTable result={result.data} />
          </CardContent>
          <div className="flex flex-wrap items-center justify-between gap-2 border-t px-5 py-3 text-xs text-muted-foreground">
            <div className="space-y-0.5">
              {result.data.notes.map((note) => (
                <div key={note}>{note}</div>
              ))}
            </div>
            <span className="flex items-center gap-1.5">
              <Printer className="size-3.5" /> {result.data.rows.length} linha(s) · gerado em {formatDateTime(result.data.generatedAt)}
            </span>
          </div>
        </Card>
      )}
    </div>
  );
}

export function ReportPage() {
  const { id } = useParams();
  const { company, user } = useAuth();
  const catalog = useReportCatalog();
  const report = catalog.data?.find((each) => each.id === id);
  if (catalog.isLoading) {
    return (
      <div>
        <PageToolbar />
        <Skeleton className="h-72" />
      </div>
    );
  }
  if (catalog.isError) {
    return (
      <div>
        <PageToolbar />
        <FormAlert message={errorMessage(catalog.error)} />
      </div>
    );
  }
  if (report?.id === 'sales-item-totals') {
    return <SalesBuilder key={JSON.stringify([company?.id, user?.id, report.columns])} report={report} Filter={ParamInput} />;
  }
  return report ? <Report key={report.id} report={report} /> : <NotFoundPage />;
}
