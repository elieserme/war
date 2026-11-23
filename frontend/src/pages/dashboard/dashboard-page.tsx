/**
 * The dashboard (06 §5, "/"): the KPIs of the period, the sales chart, the service orders by
 * status, the bills of the day, the balances, low stock and the top products. Each block comes
 * from GET /dashboard/summary, which leaves out (null) what the user cannot see.
 */
import { ReactNode, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ArrowDownCircle, ArrowUpCircle, PackageMinus, Receipt, ShoppingCart, TrendingDown, TrendingUp, Wallet } from '@/components/icons';
import { Link } from 'react-router-dom';
import { Area, AreaChart, CartesianGrid, XAxis, YAxis } from 'recharts';
import { api } from '@/api/client';
import type { DashboardPeriod, DashboardSummary, SalesChartPoint } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { useT } from '@/i18n/i18n';
import { cn } from '@/lib/utils';
import { FINANCIAL_ACCOUNT_KIND, SERVICE_ORDER_STATUS } from '@/shared/labels';
import { formatDate, formatInteger, formatMoney, formatPercent, formatQuantity, toNumber } from '@/shared/format';
import { useStore } from '@/providers/store-provider';
import { Card, CardAction, CardContent, CardDescription, CardFooter, CardHeader, CardTitle } from '@/components/ui/card';
import { ChartConfig, ChartContainer, ChartTooltip, ChartTooltipContent } from '@/components/ui/chart';
import { Skeleton } from '@/components/ui/skeleton';
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';

const PERIODS: Exclude<DashboardPeriod, 'custom'>[] = ['today', '7d', '30d', 'month'];

const chartConfig = { total: { label: 'Vendas', color: 'var(--color-primary)' } } satisfies ChartConfig;

function Kpi({ icon: Icon, label, value, hint, loading }: { icon: typeof Receipt; label: string; value: ReactNode; hint?: ReactNode; loading: boolean }) {
  return (
    // The section-cards of the dashboard example of shadcn/ui
    <Card className="@container/card">
      <CardHeader>
        <CardDescription>{label}</CardDescription>
        {loading ? <Skeleton className="h-8 w-32" /> : <CardTitle className="text-2xl font-semibold tabular-nums @[250px]/card:text-3xl">{value}</CardTitle>}
        <CardAction>
          <Icon className="size-5 text-muted-foreground" />
        </CardAction>
      </CardHeader>
      <CardFooter className="min-h-5 flex-col items-start gap-1.5 text-sm text-muted-foreground">{hint && !loading && hint}</CardFooter>
    </Card>
  );
}

function Change({ percent }: { percent: string | null }) {
  const t = useT();
  if (percent === null) return <>{t('dashboard.noPrevious')}</>;
  const value = toNumber(percent);
  const Icon = value >= 0 ? TrendingUp : TrendingDown;
  return (
    <span className={cn('inline-flex items-center gap-1', value >= 0 ? 'text-green-600' : 'text-red-600')}>
      <Icon className="size-3.5" /> {value > 0 ? '+' : ''}
      {formatPercent(percent)} {t('dashboard.vsPrevious')}
    </span>
  );
}

function Block({ title, action, children }: { title: string; action?: ReactNode; children: ReactNode }) {
  return (
    <Card className="h-full">
      <CardHeader>
        <CardTitle>{title}</CardTitle>
        {action && <CardAction>{action}</CardAction>}
      </CardHeader>
      <CardContent>{children}</CardContent>
    </Card>
  );
}

function Empty({ children }: { children: ReactNode }) {
  return <p className="py-6 text-center text-sm text-muted-foreground">{children}</p>;
}

function BillsRow({ icon: Icon, tone, label, value, to }: { icon: typeof Receipt; tone: string; label: string; value: string; to: string }) {
  return (
    <Link to={to} className="flex items-center justify-between gap-3 rounded-md px-2 py-2.5 hover:bg-accent/50">
      <span className="flex items-center gap-2 text-sm text-muted-foreground">
        <Icon className={cn('size-4', tone)} /> {label}
      </span>
      <span className="font-medium text-foreground">{formatMoney(value)}</span>
    </Link>
  );
}

export function DashboardPage() {
  const t = useT();
  const { company, can } = useAuth();
  const { storeId } = useStore();
  const [period, setPeriod] = useState<Exclude<DashboardPeriod, 'custom'>>('30d');
  const params = { storeId, period };

  const summary = useQuery({
    queryKey: ['dashboard', 'summary', company?.id, storeId, period],
    queryFn: ({ signal }) => api.get<DashboardSummary>('/dashboard/summary', params, { signal }),
  });
  const chart = useQuery({
    queryKey: ['dashboard', 'sales-chart', company?.id, storeId, period],
    queryFn: ({ signal }) =>
      api.get<SalesChartPoint[]>('/dashboard/sales-chart', { ...params, groupBy: 'day' }, { signal }),
  });

  const data = summary.data;
  const loading = summary.isLoading;
  const points = (chart.data ?? []).map((point) => ({ ...point, total: toNumber(point.total) }));

  return (
    <div className="space-y-5">
      <PageToolbar
        title={t('dashboard.title')}
        description={data ? t('dashboard.range', { from: formatDate(data.dateFrom), to: formatDate(data.dateTo) }) : undefined}
        actions={
          <ToggleGroup type="single" variant="outline" size="sm" value={period} onValueChange={(value) => value && setPeriod(value as typeof period)}>
            {PERIODS.map((item) => (
              <ToggleGroupItem key={item} value={item}>
                {t(`dashboard.period.${item}`)}
              </ToggleGroupItem>
            ))}
          </ToggleGroup>
        }
      />

      {summary.isError && <Empty>{t('dashboard.error')}</Empty>}

      <div className="grid grid-cols-1 gap-4 *:data-[slot=card]:bg-linear-to-t *:data-[slot=card]:from-primary/5 *:data-[slot=card]:to-card *:data-[slot=card]:shadow-xs @xl/main:grid-cols-2 @5xl/main:grid-cols-4 dark:*:data-[slot=card]:bg-card">
        <Kpi
          icon={Wallet}
          label={t('dashboard.kpi.revenue')}
          value={formatMoney(data?.sales.current.total)}
          hint={data && <Change percent={data.sales.totalChangePercent} />}
          loading={loading}
        />
        <Kpi icon={ShoppingCart} label={t('dashboard.kpi.sales')} value={formatInteger(data?.sales.current.count)} hint={data && t('dashboard.kpi.previous', { value: formatInteger(data.sales.previous.count) })} loading={loading} />
        <Kpi icon={Receipt} label={t('dashboard.kpi.averageTicket')} value={formatMoney(data?.sales.current.averageTicket)} hint={data && t('dashboard.kpi.previous', { value: formatMoney(data.sales.previous.averageTicket) })} loading={loading} />
        <Kpi
          icon={PackageMinus}
          label={t('dashboard.kpi.lowStock')}
          value={formatInteger(data?.lowStock)}
          hint={can('stock.read') && data && data.lowStock > 0 ? <Link className="text-primary hover:underline" to="/inventory/balances?below=min">{t('dashboard.see')}</Link> : undefined}
          loading={loading}
        />
      </div>

      <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
        <div className="lg:col-span-2">
          <Block title={t('dashboard.salesChart')}>
            {chart.isLoading ? (
              <Skeleton className="h-[280px] w-full" />
            ) : points.length === 0 ? (
              <Empty>{t('dashboard.noSales')}</Empty>
            ) : (
              <ChartContainer config={chartConfig} className="h-[280px] w-full">
                <AreaChart data={points} margin={{ left: 8, right: 8, top: 8 }}>
                  <defs>
                    <linearGradient id="fillTotal" x1="0" y1="0" x2="0" y2="1">
                      <stop offset="5%" stopColor="var(--color-total)" stopOpacity={0.3} />
                      <stop offset="95%" stopColor="var(--color-total)" stopOpacity={0} />
                    </linearGradient>
                  </defs>
                  <CartesianGrid vertical={false} strokeDasharray="3 3" />
                  <XAxis dataKey="date" tickLine={false} axisLine={false} tickMargin={8} tickFormatter={(value: string) => formatDate(value).slice(0, 5)} />
                  <YAxis tickLine={false} axisLine={false} width={80} tickFormatter={(value: number) => formatMoney(value)} />
                  <ChartTooltip
                    content={
                      <ChartTooltipContent
                        labelFormatter={(_, payload) => formatDate(payload?.[0]?.payload?.date)}
                        formatter={(value, _name, item) => (
                          <span className="flex w-full justify-between gap-4">
                            <span>{formatMoney(value)}</span>
                            <span className="text-muted-foreground">{t('dashboard.salesCount', { count: item.payload.count })}</span>
                          </span>
                        )}
                      />
                    }
                  />
                  <Area dataKey="total" type="monotone" stroke="var(--color-total)" strokeWidth={2} fill="url(#fillTotal)" />
                </AreaChart>
              </ChartContainer>
            )}
          </Block>
        </div>

        <Block title={t('dashboard.bills')}>
          {loading ? (
            <Skeleton className="h-32 w-full" />
          ) : !data?.receivable && !data?.payable ? (
            <Empty>{t('dashboard.noAccess')}</Empty>
          ) : (
            <div className="space-y-1">
              {data.receivable && (
                <>
                  <BillsRow icon={ArrowDownCircle} tone="text-blue-500" label={t('dashboard.receivableToday')} value={data.receivable.today} to="/finance/receivables?due=today" />
                  <BillsRow icon={ArrowDownCircle} tone="text-red-500" label={t('dashboard.receivableOverdue')} value={data.receivable.overdue} to="/finance/receivables?status=overdue" />
                </>
              )}
              {data.payable && (
                <>
                  <BillsRow icon={ArrowUpCircle} tone="text-amber-500" label={t('dashboard.payableToday')} value={data.payable.today} to="/finance/payables?due=today" />
                  <BillsRow icon={ArrowUpCircle} tone="text-red-500" label={t('dashboard.payableOverdue')} value={data.payable.overdue} to="/finance/payables?status=overdue" />
                </>
              )}
            </div>
          )}
        </Block>
      </div>

      <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
        {data?.serviceOrders && (
          <Block title={t('dashboard.serviceOrders')} action={<Link className="text-sm text-primary hover:underline" to="/service-orders/board">{t('dashboard.board')}</Link>}>
            {data.serviceOrders.length === 0 ? (
              <Empty>{t('dashboard.noServiceOrders')}</Empty>
            ) : (
              <ul className="space-y-2">
                {data.serviceOrders.map((row) => (
                  <li key={row.status} className="flex items-center justify-between">
                    <StatusBadge status={row.status} label={SERVICE_ORDER_STATUS[row.status]} />
                    <span className="font-medium text-foreground">{formatInteger(row.count)}</span>
                  </li>
                ))}
              </ul>
            )}
          </Block>
        )}

        {data?.accounts && (
          <Block title={t('dashboard.balances')}>
            {data.accounts.length === 0 ? (
              <Empty>{t('dashboard.noAccounts')}</Empty>
            ) : (
              <ul className="space-y-2.5">
                {data.accounts.map((account) => (
                  <li key={account.id} className="flex items-center justify-between gap-3">
                    <span className="min-w-0">
                      <span className="block truncate text-sm text-foreground">{account.name}</span>
                      <span className="block text-xs text-muted-foreground">{FINANCIAL_ACCOUNT_KIND[account.kind] ?? account.kind}</span>
                    </span>
                    <span className={cn('font-medium', toNumber(account.balance) < 0 ? 'text-red-600' : 'text-foreground')}>{formatMoney(account.balance)}</span>
                  </li>
                ))}
              </ul>
            )}
          </Block>
        )}

        <Block title={t('dashboard.topProducts')}>
          {loading ? (
            <Skeleton className="h-32 w-full" />
          ) : !data?.topProducts.length ? (
            <Empty>{t('dashboard.noSales')}</Empty>
          ) : (
            <ol className="space-y-2.5">
              {data.topProducts.map((product, index) => (
                <li key={product.productId} className="flex items-center gap-3">
                  <span className="w-5 text-sm text-muted-foreground">{index + 1}.</span>
                  <span className="min-w-0 grow">
                    <span className="block truncate text-sm text-foreground">{product.name}</span>
                    <span className="block text-xs text-muted-foreground">
                      {product.sku} · {formatQuantity(product.quantity)} un.
                    </span>
                  </span>
                  <span className="font-medium text-foreground">{formatMoney(product.total)}</span>
                </li>
              ))}
            </ol>
          )}
        </Block>
      </div>
    </div>
  );
}
