import { ReactNode, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, ArrowDownCircle, ArrowUpCircle, BellOff, FileKey2, PackageMinus } from '@/components/icons';
import { Link } from 'react-router-dom';
import { api } from '@/api/client';
import { certificateState, type FiscalSettings } from '@/api/fiscal';
import type { DashboardSummary } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { useT } from '@/i18n/i18n';
import { formatMoney, toNumber } from '@/shared/format';
import { useStore } from '@/providers/store-provider';
import { Sheet, SheetContent, SheetHeader, SheetTitle, SheetTrigger } from '@/components/ui/sheet';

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
    // The bell is on every page: its numbers follow the day without a reload
    refetchInterval: 5 * 60_000,
  });
  // The certificate A1 of the fiscal emission, 30 days before it expires (11 §3)
  const fiscal = useQuery({
    queryKey: ['fiscal', 'settings', company?.id],
    queryFn: ({ signal }) => api.get<FiscalSettings>('/fiscal/settings', undefined, { signal }),
    enabled: can('fiscal.read'),
    staleTime: 5 * 60_000,
  });
  const summary = query.data;
  const notices: Notice[] = [];
  const certificate = fiscal.data?.certificate;
  if (certificate && (certificate.expired || certificate.daysLeft <= 30)) {
    notices.push({
      key: 'certificate',
      icon: FileKey2,
      tone: certificate.expired ? 'text-red-500' : 'text-amber-500',
      title: t(certificate.expired ? 'layout.notices.certificateExpired' : 'layout.notices.certificateExpiring'),
      detail: certificateState(certificate).label,
      to: '/settings/fiscal',
    });
  }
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
  // The sales made offline that took more stock than there was (docs/12 §4.2)
  if (summary && summary.salesToReview > 0) {
    notices.push({
      key: 'sales-to-review',
      icon: AlertTriangle,
      tone: 'text-amber-500',
      title: t('layout.notices.salesToReview'),
      detail: t('layout.notices.salesToReviewCount', { count: summary.salesToReview }),
      to: '/sales/orders?stockReview=true',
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
        <SheetHeader className="border-b">
          <SheetTitle>{t('layout.notices.title')}</SheetTitle>
        </SheetHeader>
        <div className="flex-1 overflow-y-auto">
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
                    <span className="block text-sm font-medium text-foreground">{notice.title}</span>
                    <span className="block text-xs text-muted-foreground">{notice.detail}</span>
                  </span>
                </Link>
              </li>
            ))}
          </ul>
        </div>
      </SheetContent>
    </Sheet>
  );
}
