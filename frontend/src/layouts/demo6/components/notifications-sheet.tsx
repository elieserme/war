import { ReactNode, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, ArrowDownCircle, ArrowUpCircle, BellOff, PackageMinus } from 'lucide-react';
import { Link } from 'react-router-dom';
import { api } from '@/api/client';
import type { DashboardSummary } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { useT } from '@/i18n/i18n';
import { formatMoney, toNumber } from '@/shared/format';
import { useStore } from '@/providers/store-provider';
import { Sheet, SheetBody, SheetContent, SheetHeader, SheetTitle, SheetTrigger } from '@/components/ui/sheet';

interface Notice {
  key: string;
  icon: typeof AlertTriangle;
  tone: string;
  title: string;
  detail: string;
  to: string;
}

/** What needs attention today (06 §5: notifications), from the summary of the dashboard. */
export function useNotices(): { notices: Notice[]; loading: boolean } {
  const t = useT();
  const { can, company } = useAuth();
  const { storeId } = useStore();
  const query = useQuery({
    queryKey: ['dashboard', 'summary', company?.id, storeId, 'today'],
    queryFn: ({ signal }) => api.get<DashboardSummary>('/dashboard/summary', { storeId, period: 'today' }, { signal }),
    enabled: can('dashboard.read'),
    staleTime: 60_000,
  });
  const summary = query.data;
  const notices: Notice[] = [];
  if (summary?.receivable && toNumber(summary.receivable.overdue) > 0) {
    notices.push({
      key: 'receivable-overdue',
      icon: ArrowDownCircle,
      tone: 'text-red-500',
      title: t('layout.notices.receivableOverdue'),
      detail: formatMoney(summary.receivable.overdue),
      to: '/finance/receivables?status=overdue',
    });
  }
  if (summary?.receivable && toNumber(summary.receivable.today) > 0) {
    notices.push({
      key: 'receivable-today',
      icon: ArrowDownCircle,
      tone: 'text-blue-500',
      title: t('layout.notices.receivableToday'),
      detail: formatMoney(summary.receivable.today),
      to: '/finance/receivables?due=today',
    });
  }
  if (summary?.payable && toNumber(summary.payable.overdue) > 0) {
    notices.push({
      key: 'payable-overdue',
      icon: ArrowUpCircle,
      tone: 'text-red-500',
      title: t('layout.notices.payableOverdue'),
      detail: formatMoney(summary.payable.overdue),
      to: '/finance/payables?status=overdue',
    });
  }
  if (summary?.payable && toNumber(summary.payable.today) > 0) {
    notices.push({
      key: 'payable-today',
      icon: ArrowUpCircle,
      tone: 'text-amber-500',
      title: t('layout.notices.payableToday'),
      detail: formatMoney(summary.payable.today),
      to: '/finance/payables?due=today',
    });
  }
  if (summary && summary.lowStock > 0) {
    notices.push({
      key: 'low-stock',
      icon: PackageMinus,
      tone: 'text-amber-500',
      title: t('layout.notices.lowStock'),
      detail: t('layout.notices.lowStockCount', { count: summary.lowStock }),
      to: '/inventory/balances?below=min',
    });
  }
  return { notices, loading: query.isLoading };
}

export function NotificationsSheet({ trigger }: { trigger: (count: number) => ReactNode }) {
  const t = useT();
  const [open, setOpen] = useState(false);
  const { notices, loading } = useNotices();
  return (
    <Sheet open={open} onOpenChange={setOpen}>
      <SheetTrigger asChild>{trigger(notices.length)}</SheetTrigger>
      <SheetContent className="w-full gap-0 p-0 sm:w-[420px] sm:max-w-none">
        <SheetHeader className="border-b border-border p-5">
          <SheetTitle>{t('layout.notices.title')}</SheetTitle>
        </SheetHeader>
        <SheetBody className="p-0">
          {!loading && notices.length === 0 && (
            <div className="flex flex-col items-center gap-2 px-5 py-14 text-center text-sm text-muted-foreground">
              <BellOff className="size-8" />
              {t('layout.notices.empty')}
            </div>
          )}
          <ul className="divide-y divide-border">
            {notices.map((notice) => (
              <li key={notice.key}>
                <Link to={notice.to} onClick={() => setOpen(false)} className="flex items-center gap-3 px-5 py-4 hover:bg-accent/50">
                  <notice.icon className={`size-5 shrink-0 ${notice.tone}`} />
                  <span className="min-w-0 grow">
                    <span className="block text-sm font-medium text-mono">{notice.title}</span>
                    <span className="block text-xs text-muted-foreground">{notice.detail}</span>
                  </span>
                </Link>
              </li>
            ))}
          </ul>
        </SheetBody>
      </SheetContent>
    </Sheet>
  );
}
