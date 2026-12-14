/**
 * The sales chart of the dashboard. A file of its own, loaded after the page (lazy in
 * dashboard-page.tsx): recharts is the heaviest library of the app and only this chart uses it,
 * so the numbers of the dashboard do not wait for it.
 */
import { Area, AreaChart, CartesianGrid, XAxis, YAxis } from 'recharts';
import type { SalesChartPoint } from '@/api/types';
import { useT } from '@/i18n/i18n';
import { formatDate, formatMoney } from '@/shared/format';
import { ChartConfig, ChartContainer, ChartTooltip, ChartTooltipContent } from '@/components/ui/chart';

const chartConfig = { total: { label: 'Vendas', color: 'var(--color-primary)' } } satisfies ChartConfig;

/** A point of the chart: the total as a number, for the axis */
export type SalesPoint = Omit<SalesChartPoint, 'total'> & { total: number };

export default function SalesChart({ points }: { points: SalesPoint[] }) {
  const t = useT();
  return (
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
  );
}
