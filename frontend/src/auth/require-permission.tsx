import { ReactNode } from 'react';
import { ShieldAlert } from '@/components/icons';
import { Link } from 'react-router-dom';
import { useT } from '@/i18n/i18n';
import { Button } from '@/components/ui/button';
import { useAuth } from './auth-context';

/** Shows the page only with the permission (any of them, when a list). */
export function RequirePermission({ permission, children }: { permission?: string | string[]; children: ReactNode }) {
  const { can } = useAuth();
  const t = useT();
  const allowed = Array.isArray(permission) ? permission.some(can) : can(permission);
  if (allowed) return <>{children}</>;
  return (
    <div className="flex flex-col items-center justify-center gap-4 py-20 text-center">
      <ShieldAlert className="size-12 text-muted-foreground" />
      <h1 className="text-lg font-semibold text-foreground">{t('errors.forbidden.title')}</h1>
      <p className="max-w-md text-sm text-muted-foreground">{t('errors.forbidden.description')}</p>
      <Button asChild variant="outline">
        <Link to="/">{t('errors.backHome')}</Link>
      </Button>
    </div>
  );
}
