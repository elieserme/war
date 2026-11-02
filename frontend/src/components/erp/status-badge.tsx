import { Badge } from '@/components/ui/badge';

type Variant = 'secondary' | 'warning' | 'primary' | 'success' | 'destructive';

/** The color of each status (06 §9). */
const VARIANTS: Record<string, Variant> = {
  draft: 'secondary',
  open: 'secondary',
  quote: 'warning',
  awaiting_approval: 'warning',
  awaiting_parts: 'warning',
  partial: 'warning',
  partially_received: 'warning',
  counting: 'primary',
  closed: 'success',
  confirmed: 'primary',
  approved: 'primary',
  diagnosing: 'primary',
  in_progress: 'primary',
  sent: 'primary',
  completed: 'success',
  paid: 'success',
  delivered: 'success',
  received: 'success',
  cancelled: 'destructive',
  overdue: 'destructive',
  expired: 'destructive',
};

export const statusVariant = (status: string): Variant => VARIANTS[status] ?? 'secondary';

export function StatusBadge({ status, label }: { status: string; label?: string }) {
  return (
    <Badge variant={statusVariant(status)} appearance="light" size="md">
      {label ?? status}
    </Badge>
  );
}
